using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Import;

public class PunchImporterApiRowTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("T+8", TimeSpan.FromHours(8), "T+8", "T+8");
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 9, 3);
    private static readonly IReadOnlyDictionary<string, Guid> Ids = new Dictionary<string, Guid> { ["u001"] = EmployeeId };

    private static PunchRow Row(bool fromApi, string status = "正常")
        => new(1, "u001", "", null, "规则A", "上班", Day, new TimeSpan(8, 59, 0), false, status, null, fromApi);

    private static PunchParseResult Parsed(PunchRow row) => new(new[] { row }, Array.Empty<ImportRowError>(), Array.Empty<PunchSnapshotRow>(), null);

    private static IPunchRecordRepository Stored(params PunchRecord[] punches)
    {
        var repository = Substitute.For<IPunchRecordRepository>();
        repository.GetListByExternalIdsAsync(PunchSource.WeCom, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(punches.ToList());
        repository.GetExistingMinutesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<Guid, HashSet<DateTime>>());
        return repository;
    }

    [Fact]
    public async Task PunchImporter_FromApi_ExistingKey_KeepsMarks()
    {
        // 库里这条来自 Excel：带「失效」标记与假勤文字，这些接口给不出
        var row = Row(fromApi: true);
        var stored = new PunchRecord(Guid.NewGuid(), null, EmployeeId, WeComTimeParser.ToUtc(row.LocalPunchTime, Tz), PunchSource.WeCom, PunchKind.Normal,
                PunchImporter.Key(row), Guid.NewGuid(), "上班｜失效｜假勤：请假")
            .SetWeComMarks(PunchType.CheckIn, WeComPunchMark.Invalid);
        var importer = Wire(new PunchImporter(Stored(stored)));

        var plan = await importer.PlanAsync(Parsed(row), Ids, Guid.NewGuid(), Tz);
        await importer.ApplyAsync(plan);

        var outcome = plan.Outcomes.ShouldHaveSingleItem();
        (outcome.Action, outcome.SkipReason).ShouldBe((ImportAction.Skipped, ImportSkipReason.NoChange));
        plan.ToUpdate.ShouldBeEmpty();
        stored.WeComMark.ShouldBe(WeComPunchMark.Invalid);
        stored.Remark.ShouldBe("上班｜失效｜假勤：请假");
    }

    [Fact]
    public async Task PunchImporter_ExcelAfterApi_WritesMarks()
    {
        var apiRow = Row(fromApi: true);
        var fromApi = (await Wire(new PunchImporter(Stored())).PlanAsync(Parsed(apiRow), Ids, Guid.NewGuid(), Tz)).ToInsert.ShouldHaveSingleItem();
        fromApi.WeComMark.ShouldBe(WeComPunchMark.None);

        var importer = Wire(new PunchImporter(Stored(fromApi)));
        var plan = await importer.PlanAsync(Parsed(Row(fromApi: false, status: "失效打卡")), Ids, Guid.NewGuid(), Tz);
        await importer.ApplyAsync(plan);

        plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        fromApi.WeComMark.ShouldBe(WeComPunchMark.Invalid);
    }

    internal static T Wire<T>(T service, IReadOnlyList<ClosedRange>? closedRanges = null, DateTime? nowUtc = null) where T : Volo.Abp.Domain.Services.DomainService
    {
        var closed = Substitute.For<IClosedPeriodGuard>();
        closed.GetClosedRangesAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>()).Returns(closedRanges ?? Array.Empty<ClosedRange>());
        var clock = Substitute.For<IClock>();
        clock.Now.Returns(nowUtc ?? new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
        var services = new ServiceCollection();
        services.AddSingleton(closed);
        services.AddSingleton(clock);
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        service.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
        return service;
    }
}
