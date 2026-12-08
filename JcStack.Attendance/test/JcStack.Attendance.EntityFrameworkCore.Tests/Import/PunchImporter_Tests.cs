using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class PunchImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private readonly PunchImporter _importer;
    private readonly EmployeeDirectorySync _sync;
    private readonly IPunchRecordRepository _punches;

    public PunchImporter_Tests()
    {
        _importer = GetRequiredService<PunchImporter>();
        _sync = GetRequiredService<EmployeeDirectorySync>();
        _punches = GetRequiredService<IPunchRecordRepository>();
    }

    private static PunchParseResult ParseFixture()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("punch.xlsx"));
        return new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream);
    }

    private async Task<ImportPlan<PunchRecord>> ImportOnceAsync(Guid batchId)
    {
        var parsed = ParseFixture();
        return await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(parsed.Rows.Select(r => r.Account).Distinct().Select(a => new DirectoryEntry(a, null, null)).ToList(), dryRun: false);
            var plan = await _importer.PlanAsync(parsed, dir.EmployeeIdsByAccount, batchId, Shanghai);
            await _importer.ApplyAsync(plan);
            return plan;
        });
    }

    [Fact]
    public async Task Should_Create_Punches_Skip_Rows_Without_Time_Merge_Same_Minute_And_Update_On_Reimport()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var first = Guid.NewGuid();
        var plan = await ImportOnceAsync(first);

        plan.Count(ImportAction.Created).ShouldBe(15);
        plan.Count(ImportAction.Skipped).ShouldBe(7);
        plan.Count(ImportAction.Failed).ShouldBe(0);

        // 没打卡的槽位要按企微的状态分两类：请假批下来的「无需打卡」与人确实没打的「缺卡」。
        // 合成一类会让报告只说「无实际打卡时间 N」，而真实数据里这个 N 有八成是请假。
        var byReason = plan.Outcomes.Where(o => o.Action == ImportAction.Skipped)
            .GroupBy(o => o.SkipReason).ToDictionary(g => g.Key, g => g.Count());
        byReason[ImportSkipReason.LeaveNoPunchRequired].ShouldBe(4);
        byReason[ImportSkipReason.MissingPunch].ShouldBe(2);
        byReason[ImportSkipReason.DuplicateMinute].ShouldBe(1);
        byReason.Values.Sum().ShouldBe(plan.Count(ImportAction.Skipped));
        plan.DataFrom.ShouldBe(new DateOnly(2026, 8, 3));
        plan.DataTo.ShouldBe(new DateOnly(2026, 8, 5));

        var night = await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.WeCom, "u003|2026-08-04 02:03"));
        night!.PunchTimeUtc.ShouldBe(new DateTime(2026, 8, 3, 18, 3, 0, DateTimeKind.Utc));   // 次日 02:03 本地
        night.Remark.ShouldBe("下班｜正常｜人脸识别");
        var outing = await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.WeCom, "u002|2026-08-03 14:00"));
        outing!.Kind.ShouldBe(PunchKind.Outing);
        var withRequest = await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.WeCom, "u001|2026-08-04 18:00"));
        withRequest!.Remark.ShouldBe("下班｜正常(补卡)｜假勤：补卡申请（08-04 18:00）");
        var withoutRequest = await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.WeCom, "u002|2026-08-04 09:10"));
        withoutRequest!.Remark.ShouldBe("上班｜迟到10分钟");

        var again = await ImportOnceAsync(Guid.NewGuid());

        again.Count(ImportAction.Updated).ShouldBe(15);
        again.Count(ImportAction.Created).ShouldBe(0);
        var all = await WithUnitOfWorkAsync(() => _punches.GetListByExternalIdsAsync(PunchSource.WeCom, again.Outcomes.Where(o => o.ExternalRecordId != null).Select(o => o.ExternalRecordId!).Distinct().ToList()));
        all.Count.ShouldBe(15);
        all.ShouldAllBe(p => p.ImportBatchId == first);   // Updated 不改创建批次，回滚只删本批创建的记录
    }

    [Fact]
    public async Task Should_Skip_WeCom_Row_When_Makeup_Punch_Already_Occupies_The_Minute()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        var makeupImporter = GetRequiredService<MakeupImporter>();
        using var makeupStream = File.OpenRead(FixturePaths.WeCom("makeup.xlsx"));
        var makeupParsed = new WeComMakeupFormat().Parse(new MiniExcelWeComFileReader(), makeupStream);
        var u001Id = await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(makeupParsed.Rows.Select(r => new DirectoryEntry(r.Account, null, null)).ToList(), dryRun: false);
            var makeupPlan = await makeupImporter.PlanAsync(makeupParsed, dir.EmployeeIdsByAccount, Guid.NewGuid(), Shanghai);
            await makeupImporter.ApplyAsync(makeupPlan);
            return dir.EmployeeIdsByAccount["u001"];
        });

        var plan = await ImportOnceAsync(Guid.NewGuid());

        plan.Count(ImportAction.Created).ShouldBe(14);
        plan.Count(ImportAction.Skipped).ShouldBe(8);
        plan.Count(ImportAction.Failed).ShouldBe(0);

        // 08-04 当天 u001 另有 11:50、13:20 两笔正常打卡；18:00 那笔已被补卡占用，打卡文件该行 Skipped，不重复生成
        var u001Punches = await WithUnitOfWorkAsync(() => _punches.GetListAsync(u001Id, new DateTime(2026, 8, 4, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 8, 5, 0, 0, 0, DateTimeKind.Utc)));
        u001Punches.Count.ShouldBe(3);
        var eighteen = u001Punches.Single(p => p.PunchTimeUtc == new DateTime(2026, 8, 4, 10, 0, 0, DateTimeKind.Utc));
        eighteen.Source.ShouldBe(PunchSource.Makeup);
    }

    private async Task ImportRowsAsync(params PunchRow[] rows)
    {
        var parsed = new PunchParseResult(rows, Array.Empty<ImportRowError>(), Array.Empty<PunchSnapshotRow>(), null);
        await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(rows.Select(r => r.Account).Distinct().Select(a => new DirectoryEntry(a, null, null)).ToList(), dryRun: false);
            await _importer.ApplyAsync(await _importer.PlanAsync(parsed, dir.EmployeeIdsByAccount, Guid.NewGuid(), Shanghai));
        });
    }

    private static PunchRow Row(int no, string type, string time, string status)
        => new(no, "u001", "u001", null, null, type, new DateOnly(2026, 7, 24), TimeSpan.Parse(time), false, status);

    [Fact]
    public async Task Stores_The_WeCom_Side_And_Invalid_Or_Calibrated_Mark_On_Create_And_Update()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        await ImportRowsAsync(
            Row(1, "上班", "08:38", "正常｜人脸识别"),
            Row(2, "下班", "17:30", "正常(管理员校准)"),
            Row(3, "下班", "18:03", "正常｜人脸识别"));
        // 管理员事后校准：再导一次，原始 18:03 变成失效
        await ImportRowsAsync(
            Row(1, "上班", "08:38", "正常｜人脸识别"),
            Row(2, "下班", "17:30", "正常(管理员校准)"),
            Row(3, "下班", "18:03", "失效 早退5分钟｜人脸识别"));

        var all = await WithUnitOfWorkAsync(() => _punches.GetListAsync());
        PunchRecord At(string hhmm) => all.Single(p => p.ExternalRecordId == $"u001|2026-07-24 {hhmm}");
        At("08:38").WeComSide.ShouldBe(PunchType.CheckIn);
        At("08:38").WeComMark.ShouldBe(WeComPunchMark.None);
        At("17:30").WeComSide.ShouldBe(PunchType.CheckOut);
        At("17:30").WeComMark.ShouldBe(WeComPunchMark.Calibrated);
        At("18:03").WeComMark.ShouldBe(WeComPunchMark.Invalid);
    }
}
