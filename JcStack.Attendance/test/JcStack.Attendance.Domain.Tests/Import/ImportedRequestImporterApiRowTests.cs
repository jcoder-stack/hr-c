using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using NSubstitute;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

/// <summary>接口同步每次都会把窗口内的审批整批拉回来；库里先有的那条按 Excel 行建，再用接口行重导。</summary>
public class ImportedRequestImporterApiRowTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("T+8", TimeSpan.FromHours(8), "T+8", "T+8");
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly IReadOnlyDictionary<string, Guid> Ids = new Dictionary<string, Guid> { ["u001"] = EmployeeId };
    private static readonly DateTime Completed = new(2026, 9, 2, 10, 0, 0);

    private readonly IPunchRecordRepository _punches = Substitute.For<IPunchRecordRepository>();

    public ImportedRequestImporterApiRowTests()
    {
        _punches.GetExistingMinutesAsync(Arg.Any<Guid>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns(new HashSet<DateTime>());
    }

    private static ApprovalHead Head(WeComApprovalStatus status, bool fromApi, DateTime? completed = null, string? change = null)
        => fromApi
            ? new ApprovalHead(1, "SP-1", "u001", "", status, new DateTime(2026, 9, 1, 9, 0, 0), completed ?? Completed,
                change switch { "reason" => "改了事由", "sameReason" => "家中有事", _ => null }, null, change == "comment" ? "已同意|测试乙 已同意  9/1 10:00" : null, true)
            : new ApprovalHead(1, "SP-1", "u001", "某人", status, new DateTime(2026, 9, 1, 9, 0, 0), completed ?? Completed, "家中有事", "备注", "同意");

    /// <summary>只有 Excel 有的明细字段：接口行里为空。</summary>
    private static string? Excel(ApprovalHead head, string value) => head.FromApi ? null : value;

    private static LeaveRow HourLeave(ApprovalHead head, string? change = null)
        => new(head, change == "category" ? "年假类别" : Excel(head, "假期类别"), change == "type" ? "病假" : "事假", RequestGranularity.Hourly, new DateOnly(2026, 9, 3), new DateOnly(2026, 9, 3), null, null,
            new DateTime(2026, 9, 3, 9, 0, 0), new DateTime(2026, 9, 3, change == "end" ? 12 : 11, 0, 0),
            "2小时", change == "duration" ? 2.5m : 2m, DurationUnit.Hours);

    private static LeaveRow HalfDayLeave(ApprovalHead head, string? change = null)
        => new(head, Excel(head, "假期类别"), "年假", RequestGranularity.HalfDay, new DateOnly(2026, 9, 3), new DateOnly(2026, 9, 4), DayPart.Afternoon,
            change == "endPart" ? DayPart.Afternoon : DayPart.Morning, null, null, "1天", 1m, DurationUnit.Days);

    private static OutingRow Outing(ApprovalHead head, string? change = null)
        => new(head, new DateTime(2026, 9, 3, 14, 0, 0), new DateTime(2026, 9, 3, change == "end" ? 17 : 16, change == "minute" ? 1 : 0, 0), change == "location" ? "另一个现场" : Excel(head, "客户现场"), "2小时", 2m, DurationUnit.Hours);

    private static BusinessTripRow Trip(ApprovalHead head, string? change = null)
        => new(head, new DateOnly(2026, 9, 3), change == "startPart" ? DayPart.Afternoon : DayPart.Morning,
            new DateOnly(2026, 9, change == "dateTo" ? 6 : 5), DayPart.Afternoon, change == "destination" ? "北京" : Excel(head, "上海"), "3天", 3m, DurationUnit.Days);

    private static MakeupRow Makeup(ApprovalHead head, string? change = null)
        => new(head, new DateOnly(2026, 9, 3), PunchType.CheckIn, "上班-未打卡", new DateTime(2026, 9, 3, 9, change == "time" ? 1 : 0, 0));

    private sealed record Reimport(ImportPlan<ImportedRequestBase> Plan, ImportedRequestBase Stored, MakeupImportPlan? MakeupPlan);

    /// <summary>先用 Excel 行建出库里那条（状态 <paramref name="stored"/>），再用 <paramref name="incoming"/> 的状态与改动重导一次。</summary>
    private Task<Reimport> ReimportAsync(string kind, WeComApprovalStatus stored, WeComApprovalStatus incoming, string? change = null,
        bool fromApi = true, DateTime? incomingCompleted = null)
    {
        var first = Head(stored, fromApi: false);
        var second = Head(incoming, fromApi, incomingCompleted, change);
        return kind switch
        {
            "leave-hour" => RunAsync(r => new LeaveImporter((ILeaveRequestRepository)r, LeaveMap()), Substitute.For<ILeaveRequestRepository>(), HourLeave(first), HourLeave(second, change)),
            "leave-halfday" => RunAsync(r => new LeaveImporter((ILeaveRequestRepository)r, LeaveMap()), Substitute.For<ILeaveRequestRepository>(), HalfDayLeave(first), HalfDayLeave(second, change)),
            "outing" => RunAsync(r => new OutingImporter((IOutingRequestRepository)r), Substitute.For<IOutingRequestRepository>(), Outing(first), Outing(second, change)),
            "trip" => RunAsync(r => new BusinessTripImporter((IBusinessTripRequestRepository)r), Substitute.For<IBusinessTripRequestRepository>(), Trip(first), Trip(second, change)),
            "makeup" => RunAsync(r => new MakeupImporter((IMakeupRequestRepository)r, _punches), Substitute.For<IMakeupRequestRepository>(), Makeup(first), Makeup(second, change)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    private static ILeaveTypeMapProvider LeaveMap()
    {
        var provider = Substitute.For<ILeaveTypeMapProvider>();
        provider.GetAsync().Returns(LeaveTypeMap.Default);
        return provider;
    }

    private static readonly DateTime SyncNow = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<Reimport> RunAsync<TRow, TRequest>(Func<IImportedRequestRepository<TRequest>, ImportedRequestImporter<TRow, TRequest>> create,
        IImportedRequestRepository<TRequest> repository, TRow first, TRow second)
        where TRow : IApprovalRow where TRequest : ImportedRequestBase
    {
        var importer = PunchImporterApiRowTests.Wire(create(repository), nowUtc: SyncNow);
        repository.GetListByExternalIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new List<TRequest>());
        var created = await importer.PlanAsync(new ApprovalParseResult<TRow>(new[] { first }, Array.Empty<ImportRowError>()), Ids, Guid.NewGuid(), Tz);
        var stored = created.ToInsert.ShouldHaveSingleItem();

        repository.GetListByExternalIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new List<TRequest> { stored });
        var plan = await importer.PlanAsync(new ApprovalParseResult<TRow>(new[] { second }, Array.Empty<ImportRowError>()), Ids, Guid.NewGuid(), Tz);
        await importer.ApplyAsync(plan);

        var view = new ImportPlan<ImportedRequestBase> { DataFrom = plan.DataFrom, DataTo = plan.DataTo };
        view.Outcomes.AddRange(plan.Outcomes); view.ToUpdate.AddRange(plan.ToUpdate); view.Mutations.AddRange(plan.Mutations);
        return new Reimport(view, stored, plan as MakeupImportPlan);
    }

    public static TheoryData<string, WeComApprovalStatus> UnchangedCases()
    {
        var data = new TheoryData<string, WeComApprovalStatus>();
        foreach (var kind in new[] { "leave-hour", "leave-halfday", "outing", "trip", "makeup" })
        foreach (var status in new[] { WeComApprovalStatus.Approved, WeComApprovalStatus.Pending, WeComApprovalStatus.Rejected, WeComApprovalStatus.Revoked })
            data.Add(kind, status);
        return data;
    }

    [Theory]
    [MemberData(nameof(UnchangedCases))]
    public async Task ImportedRequest_FromApi_SameContent_IsNoChange(string kind, WeComApprovalStatus status)
    {
        var result = await ReimportAsync(kind, status, status);

        var outcome = result.Plan.Outcomes.ShouldHaveSingleItem();
        outcome.Action.ShouldBe(ImportAction.Skipped);
        outcome.SkipReason.ShouldBe(ImportSkipReason.NoChange);
        result.Plan.Mutations.ShouldBeEmpty();
        result.Plan.ToUpdate.ShouldBeEmpty();
        result.Plan.DataFrom.ShouldBeNull();
    }

    [Theory]
    [InlineData("leave-hour", "type")]
    [InlineData("leave-hour", "end")]
    [InlineData("leave-hour", "duration")]
    [InlineData("leave-halfday", "endPart")]
    [InlineData("outing", "end")]
    [InlineData("outing", "minute")]
    [InlineData("trip", "startPart")]
    [InlineData("trip", "dateTo")]
    [InlineData("makeup", "time")]
    public async Task Api_row_with_one_changed_field_is_updated(string kind, string change)
    {
        var result = await ReimportAsync(kind, WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, change);

        result.Plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        result.Plan.ToUpdate.ShouldHaveSingleItem().ShouldBeSameAs(result.Stored);
        result.Plan.DataFrom.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("makeup", "reason")]        // 只改了显示用的文字也要更新，否则企微里改的事由永远同步不过来
    [InlineData("leave-hour", "comment")]
    [InlineData("leave-hour", "category")]
    [InlineData("outing", "location")]
    [InlineData("trip", "destination")]
    public async Task Api_row_with_only_text_changed_is_updated_without_recalculation(string kind, string change)
    {
        var result = await ReimportAsync(kind, WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, change);

        result.Plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        result.Plan.ToUpdate.ShouldHaveSingleItem().ShouldBeSameAs(result.Stored);
        // 文字不参与核算：只改文字的单不重算，否则上线后第一次同步会把窗口里所有单的人重算一遍
        result.Plan.DataFrom.ShouldBeNull();
    }

    [Fact]
    public async Task Api_text_change_on_a_revoked_request_does_not_move_the_completion_time_back()
    {
        // 撤销被同步发现时完成时间已推到那一刻；之后只改文字的接口行带的是通过那一刻，不能把门槛退回去
        var result = await ReimportAsync("leave-hour", WeComApprovalStatus.Revoked, WeComApprovalStatus.RevokedAfterApproval, "comment",
            incomingCompleted: Completed.AddDays(-1));

        result.Stored.ApprovalComment.ShouldNotBeNull();
        result.Stored.CompletedAtUtc.ShouldBe(new DateTime(2026, 9, 2, 2, 0, 0));
    }

    [Theory]
    [InlineData("sameReason")]   // 与库里相同的文字不算改动
    [InlineData(null)]           // 接口没给的文字不参与比较，库里 Excel 的值保留
    public async Task Api_text_that_is_equal_or_missing_is_no_change(string? change)
    {
        var result = await ReimportAsync("outing", WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, change);

        result.Plan.Outcomes.ShouldHaveSingleItem().SkipReason.ShouldBe(ImportSkipReason.NoChange);
        ((OutingRequest)result.Stored).Location.ShouldBe("客户现场");
        result.Stored.Reason.ShouldBe("家中有事");
    }

    [Fact]
    public async Task Changed_api_text_overwrites_the_stored_value()
    {
        var result = await ReimportAsync("trip", WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, "destination");

        ((BusinessTripRequest)result.Stored).Destination.ShouldBe("北京");
        result.Stored.Reason.ShouldBe("家中有事");
    }

    [Fact]
    public async Task Changed_api_row_writes_the_new_content()
    {
        var result = await ReimportAsync("leave-hour", WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, "end");

        ((LeaveRequest)result.Stored).EndUtc.ShouldBe(new DateTime(2026, 9, 3, 4, 0, 0));
    }

    [Theory]
    [InlineData(WeComApprovalStatus.Approved, WeComApprovalStatus.RevokedAfterApproval, ImportAction.Revoked)]
    [InlineData(WeComApprovalStatus.Approved, WeComApprovalStatus.Rejected, ImportAction.Revoked)]
    [InlineData(WeComApprovalStatus.Pending, WeComApprovalStatus.Approved, ImportAction.Updated)]
    [InlineData(WeComApprovalStatus.Pending, WeComApprovalStatus.Rejected, ImportAction.Updated)]
    public async Task Api_row_with_a_new_status_goes_through_the_status_rules(WeComApprovalStatus stored, WeComApprovalStatus incoming, ImportAction expected)
    {
        var result = await ReimportAsync("leave-hour", stored, incoming);

        result.Plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(expected);
        result.Plan.ToUpdate.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(true, ImportAction.Revoked)]
    [InlineData(false, ImportAction.Skipped)]
    public async Task Only_excel_rows_are_held_back_by_an_older_completion_time(bool fromApi, ImportAction expected)
    {
        var result = await ReimportAsync("leave-hour", WeComApprovalStatus.Approved, WeComApprovalStatus.RevokedAfterApproval,
            fromApi: fromApi, incomingCompleted: Completed.AddHours(-1));

        var outcome = result.Plan.Outcomes.ShouldHaveSingleItem();
        outcome.Action.ShouldBe(expected);
        if (!fromApi) outcome.SkipReason.ShouldBe(ImportSkipReason.StaleExport);
    }

    [Theory]
    // 审批中 → 已通过：正常流程，不打扰 HR
    [InlineData(WeComApprovalStatus.Pending, false)]
    // 撤销或驳回过的单又变回通过：反常，要核对
    [InlineData(WeComApprovalStatus.Revoked, true)]
    [InlineData(WeComApprovalStatus.Rejected, true)]
    public async Task Only_a_revoked_or_rejected_request_coming_back_approved_asks_hr_to_check(WeComApprovalStatus stored, bool reported)
    {
        var result = await ReimportAsync("leave-hour", stored, WeComApprovalStatus.Approved);

        var outcome = result.Plan.Outcomes.ShouldHaveSingleItem();
        outcome.Action.ShouldBe(ImportAction.Updated);
        outcome.ForceReport.ShouldBe(reported);
        (outcome.Message != null).ShouldBe(reported);
    }

    [Theory]
    // 接口撤销：完成时间推到本次同步，撤销前导出的「已通过」Excel 不能再越过门槛
    [InlineData(WeComApprovalStatus.RevokedAfterApproval, ImportedRequestStatus.Revoked)]
    [InlineData(WeComApprovalStatus.Rejected, ImportedRequestStatus.Rejected)]
    public async Task ImportedRequest_FromApi_Revoked_AppliesCurrentStatus(WeComApprovalStatus incoming, ImportedRequestStatus expected)
    {
        var result = await ReimportAsync("leave-hour", WeComApprovalStatus.Approved, incoming);

        result.Plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Revoked);
        result.Stored.Status.ShouldBe(expected);
        result.Stored.CompletedAtUtc.ShouldBe(SyncNow);
    }

    [Theory]
    // 接口行：同步每次都会拉回来，只计数不报
    [InlineData(true, false)]
    // Excel 行：照常报
    [InlineData(false, true)]
    public async Task Request_inside_a_closed_period_is_reported_only_for_excel(bool fromApi, bool reported)
    {
        var repository = Substitute.For<IOutingRequestRepository>();
        repository.GetListByExternalIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new List<OutingRequest>());
        var importer = PunchImporterApiRowTests.Wire(new OutingImporter(repository),
            closedRanges: new[] { new ClosedRange(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), "2026-09") });

        var plan = await importer.PlanAsync(new ApprovalParseResult<OutingRow>(new[] { Outing(Head(WeComApprovalStatus.Approved, fromApi)) }, Array.Empty<ImportRowError>()),
            Ids, Guid.NewGuid(), Tz);

        var outcome = plan.Outcomes.ShouldHaveSingleItem();
        (outcome.Action, outcome.SkipReason).ShouldBe((ImportAction.Skipped, ImportSkipReason.PeriodClosed));
        outcome.ForceReport.ShouldBe(reported);
    }

    [Fact]
    public async Task ImportedRequest_FromApi_NullText_KeepsStored()
    {
        var result = await ReimportAsync("outing", WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, "end");

        result.Plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        result.Stored.Reason.ShouldBe("家中有事");
        result.Stored.Remark.ShouldBe("备注");
        result.Stored.ApprovalComment.ShouldBe("同意");
    }

    [Theory]
    [InlineData("leave-hour", "end", "假期类别")]
    [InlineData("outing", "end", "客户现场")]
    [InlineData("trip", "dateTo", "上海")]
    public async Task Api_row_keeps_detail_fields_only_excel_has(string kind, string change, string expected)
    {
        var result = await ReimportAsync(kind, WeComApprovalStatus.Approved, WeComApprovalStatus.Approved, change);

        result.Plan.Outcomes.ShouldHaveSingleItem().Action.ShouldBe(ImportAction.Updated);
        var kept = result.Stored switch
        {
            LeaveRequest l => l.Category,
            OutingRequest o => o.Location,
            BusinessTripRequest t => t.Destination,
            _ => null
        };
        kept.ShouldBe(expected);
    }

    [Fact]
    public async Task Excel_row_without_free_text_still_clears_it()
    {
        var result = await RunAsync(r => new OutingImporter((IOutingRequestRepository)r), Substitute.For<IOutingRequestRepository>(),
            Outing(Head(WeComApprovalStatus.Approved, fromApi: false)),
            Outing(new ApprovalHead(1, "SP-1", "u001", "某人", WeComApprovalStatus.Approved, new DateTime(2026, 9, 1, 9, 0, 0), Completed, null, null, null), "end"));

        result.Stored.Reason.ShouldBeNull();
        result.Stored.ApprovalComment.ShouldBeNull();
    }

    [Fact]
    public async Task Unchanged_api_makeup_leaves_its_generated_punch_alone()
    {
        var result = await ReimportAsync("makeup", WeComApprovalStatus.Approved, WeComApprovalStatus.Approved);

        var punchId = ((MakeupRequest)result.Stored).CreatedPunchRecordId;
        punchId.ShouldNotBeNull();
        result.MakeupPlan!.PunchesToInsert.ShouldBeEmpty();
        result.MakeupPlan.PunchIdsToDelete.ShouldBeEmpty();
        await _punches.DidNotReceive().DeleteByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>());
    }
}
