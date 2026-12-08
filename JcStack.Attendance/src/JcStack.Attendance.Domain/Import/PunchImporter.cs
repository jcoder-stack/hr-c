using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

public class PunchImporter : DomainService
{
    private readonly IPunchRecordRepository _punches;

    public PunchImporter(IPunchRecordRepository punches) => _punches = punches;

    protected IClosedPeriodGuard ClosedPeriods => LazyServiceProvider.LazyGetRequiredService<IClosedPeriodGuard>();
    protected IWeComRawPunchRowRepository RawRows => LazyServiceProvider.LazyGetRequiredService<IWeComRawPunchRowRepository>();

    public static string Key(PunchRow row) => row.Account + "|" + row.LocalPunchTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public virtual async Task<ImportPlan<PunchRecord>> PlanAsync(PunchParseResult parsed, IReadOnlyDictionary<string, Guid> employeeIds, Guid batchId, TimeZoneInfo tz)
    {
        var plan = new ImportPlan<PunchRecord>();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, e.ExternalRecordId, e.EmployeeExternalId, e.Message));
        foreach (var r in parsed.Rows) plan.TrackDate(r.Date);

        var keys = parsed.Rows.Where(r => r.HasPunch).Select(Key).Distinct().ToList();
        var existing = (await _punches.GetListByExternalIdsAsync(PunchSource.WeCom, keys)).ToDictionary(p => p.ExternalRecordId);
        var seen = new HashSet<string>();

        // 补卡可能先于打卡文件导入生成打卡；同人同分钟已占用时打卡文件该行让位，不重复生成
        var occupied = plan.DataFrom.HasValue && plan.DataTo.HasValue
            ? await _punches.GetExistingMinutesAsync(employeeIds.Values.Distinct().ToList(),
                WeComTimeParser.ToUtc(plan.DataFrom.Value.AddDays(-1), TimeSpan.Zero, tz),
                WeComTimeParser.ToUtc(plan.DataTo.Value.AddDays(2), TimeSpan.Zero, tz))
            : new Dictionary<Guid, HashSet<DateTime>>();
        var closed = plan.DataFrom.HasValue && plan.DataTo.HasValue ? await ClosedPeriods.GetClosedRangesAsync(plan.DataFrom.Value, plan.DataTo.Value) : Array.Empty<ClosedRange>();

        foreach (var row in parsed.Rows)
        {
            // 企微一个排班槽位一行，没打卡的槽位也占一行。按状态分两类，否则报告只会说「无实际打卡时间 5227」——
            // 而 2026-08 那 5227 里有 4637 是已批准的请假，不分开就看不出这个数其实不用担心。
            if (!row.HasPunch)
            {
                var reason = WeComPunchFormat.IsNoPunchRequired(row.Status) ? ImportSkipReason.LeaveNoPunchRequired : ImportSkipReason.MissingPunch;
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, "无实际打卡时间", SkipReason: reason));
                continue;
            }
            if (!employeeIds.TryGetValue(row.Account, out var employeeId)) { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, "账号未绑定员工", SkipReason: ImportSkipReason.AccountNotBound)); continue; }

            var key = Key(row);
            var closedHit = closed.FirstIntersecting(row.Date, row.Date);
            if (closedHit != null) { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, key, row.Account, $"周期 {closedHit.Code} 已封账", ForceReport: true, SkipReason: ImportSkipReason.PeriodClosed)); continue; }
            if (!seen.Add(key)) { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, key, row.Account, "同人同分钟重复打卡，已合并", SkipReason: ImportSkipReason.DuplicateMinute)); continue; }

            var punchUtc = WeComTimeParser.ToUtc(row.LocalPunchTime, tz);
            var kind = row.IsOuting ? PunchKind.Outing : PunchKind.Normal;
            // 企微的假勤申请标记只用于与审批数据人工对照，不参与核算，原样留在备注里
            var remark = $"{row.PunchTypeText}｜{row.Status}";
            if (!string.IsNullOrWhiteSpace(row.RequestText)) remark += $"｜假勤：{row.RequestText}";
            remark = TextClip.Clip(remark, AttendanceConsts.MaxRemarkLength)!;
            var side = WeComPunchStatus.SideOf(row.PunchTypeText);
            var mark = WeComPunchStatus.MarkOf(row.Status);
            if (existing.TryGetValue(key, out var punch))
            {
                // 同键即同人同分钟；接口给不出失效 / 校准标记与假勤文字，文件来的卡保留库里的值，接口写入的卡以接口为准
                if (row.FromApi)
                {
                    if (!punch.IsApiSynced || (punch.Kind == kind && punch.Remark == remark && punch.WeComSide == side && punch.WeComMark == mark))
                    {
                        plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, key, row.Account, null, SkipReason: ImportSkipReason.NoChange));
                        continue;
                    }
                    plan.Mutations.Add(() => punch.Update(kind, remark).SetWeComMarks(side, mark));
                    plan.ToUpdate.Add(punch);
                    plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Updated, key, row.Account, null));
                    continue;
                }
                plan.Mutations.Add(() =>
                {
                    punch.Update(kind, remark).SetWeComMarks(side, mark);
                    if (punch.IsApiSynced) punch.AdoptFromFile(batchId);
                });
                plan.ToUpdate.Add(punch);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Updated, key, row.Account, null));
            }
            else if (occupied.TryGetValue(employeeId, out var minutes) && minutes.Contains(punchUtc))
            {
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, key, row.Account, "同分钟已有补卡生成的打卡", SkipReason: ImportSkipReason.MakeupAlreadyPresent));
            }
            else
            {
                var created = new PunchRecord(GuidGenerator.Create(), CurrentTenant.Id, employeeId, punchUtc, PunchSource.WeCom, kind, key, batchId, remark).SetWeComMarks(side, mark);
                plan.ToInsert.Add(row.FromApi ? created.MarkApiSynced() : created);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Created, key, row.Account, null));
            }
        }
        return plan;
    }

    /// <summary>原文以最新一份文件为准：同一张表、文件里的账号、文件覆盖的日期范围先清后写。
    /// 不看封账：原文不进核算，已封账的月份也要能补导过来对照。</summary>
    public virtual async Task SaveRawRowsAsync(IReadOnlyList<WeComRawRow> rows, Guid batchId)
    {
        foreach (var sheet in rows.GroupBy(r => r.Sheet))
            await RawRows.DeleteRangeAsync(sheet.Key, sheet.Select(r => r.Account).Distinct().ToList(), sheet.Min(r => r.Date), sheet.Max(r => r.Date));
        await RawRows.InsertBulkAsync(rows.Select(r => new WeComRawPunchRow(GuidGenerator.Create(), CurrentTenant.Id, batchId, r.Sheet, r.Account, r.Date, r.RowNo, r.Cells)).ToList());
    }

    public virtual async Task ApplyAsync(ImportPlan<PunchRecord> plan)
    {
        foreach (var m in plan.Mutations) m();
        if (plan.ToInsert.Count > 0) await _punches.InsertManyAsync(plan.ToInsert);
        if (plan.ToUpdate.Count > 0) await _punches.UpdateManyAsync(plan.ToUpdate);
    }
}
