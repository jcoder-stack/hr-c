using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Request;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>
/// 审批类导入的状态同步：库里没有的行一律落库并带上文件里的状态，已有的行按文件状态更新。
/// 只有已通过的行参与核算，其余状态只作为复核时的上下文；已生效的单被撤销 / 驳回 / 退回重审时记 Revoked 并撤回附带效果。
/// 同批重复审批编号 → 后者 Failed。子类只负责字段填充与附带效果。
/// </summary>
public abstract class ImportedRequestImporter<TRow, TRequest> : DomainService
    where TRow : IApprovalRow
    where TRequest : ImportedRequestBase
{
    protected IImportedRequestRepository<TRequest> Repository { get; }

    protected ImportedRequestImporter(IImportedRequestRepository<TRequest> repository) => Repository = repository;

    protected IClosedPeriodGuard ClosedPeriods => LazyServiceProvider.LazyGetRequiredService<IClosedPeriodGuard>();

    protected virtual ImportPlan<TRequest> NewPlan() => new();
    /// <summary>Plan 前的一次性准备（如加载映射、预取打卡分钟）。</summary>
    protected virtual Task PrepareAsync(ApprovalParseResult<TRow> parsed, IReadOnlyDictionary<string, Guid> employeeIds, TimeZoneInfo tz, ImportPlan<TRequest> plan) => Task.CompletedTask;
    /// <summary>返回 null 表示通过；否则为 Failed 消息。</summary>
    protected virtual string? Validate(TRow row) => null;
    protected abstract (DateOnly From, DateOnly To) RangeOf(TRow row);
    /// <summary>只造空实体，字段由基类随后统一走 Fill 填——状态要在 Fill 之前定好，附带效果才知道该不该生成。</summary>
    protected abstract TRequest NewEntity(Guid id, Guid employeeId, TRow row, Guid batchId);
    protected abstract void Fill(TRequest entity, TRow row, TimeZoneInfo tz, ImportPlan<TRequest> plan);
    /// <summary>库内明细与这一行经 <see cref="Fill"/> 会写下的值是否一致，按实体存储的口径比较；只用于接口行判断「没有变化」。</summary>
    protected abstract bool SameContent(TRequest current, TRow row, TimeZoneInfo tz);

    /// <summary>各类单自己的显示文字（请假类别、外出地点、出差目的地）是否相同；不参与核算。</summary>
    protected virtual bool SameDetailText(TRequest current, TRow row) => true;
    protected virtual void OnRevoke(TRequest entity, ImportPlan<TRequest> plan) { }
    protected virtual Task ApplyExtrasAsync(ImportPlan<TRequest> plan) => Task.CompletedTask;

    public virtual async Task<ImportPlan<TRequest>> PlanAsync(ApprovalParseResult<TRow> parsed, IReadOnlyDictionary<string, Guid> employeeIds, Guid batchId, TimeZoneInfo tz)
    {
        var plan = NewPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, e.ExternalRecordId, e.EmployeeExternalId, e.Message));
        await PrepareAsync(parsed, employeeIds, tz, plan);
        var ranges = parsed.Rows.Select(RangeOf).ToList();
        var closed = ranges.Count > 0 ? await ClosedPeriods.GetClosedRangesAsync(ranges.Min(r => r.From), ranges.Max(r => r.To)) : Array.Empty<ClosedRange>();

        var existing = (await Repository.GetListByExternalIdsAsync(parsed.Rows.Select(r => r.ExternalRecordId).Distinct().ToList())).ToDictionary(x => x.ExternalRecordId);
        var seen = new HashSet<string>();

        foreach (var row in parsed.Rows)
        {
            if (!seen.Add(row.ExternalRecordId))
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, row.ExternalRecordId, row.Account, "同一文件内审批编号重复")); continue; }

            var (rowFrom, rowTo) = RangeOf(row);
            var fullyClosed = closed.Contains(rowFrom, rowTo);
            // 接口每次同步都会把列表窗口里的单整批拉回来，封账周期里的单每次都报一行就成了噪音；只计数，Excel 行照常报
            if (fullyClosed != null) { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, row.ExternalRecordId, row.Account, $"周期 {fullyClosed.Code} 已封账", ForceReport: !row.Head.FromApi, SkipReason: ImportSkipReason.PeriodClosed)); continue; }
            // 企微只导出起止都落在导出范围内的申请，跨周期的申请只能随宽窗口文件在上一周期封账后才到；
            // 封账日的核算结果已定格不会被改动，未封账的那几天必须有这条申请，所以只碰到一部分的照常入库
            var touched = closed.Intersecting(rowFrom, rowTo).Select(r => r.Code).ToList();
            var closedNote = touched.Count > 0 ? $"周期 {string.Join("、", touched)} 已封账，该部分不重算" : null;

            existing.TryGetValue(row.ExternalRecordId, out var current);
            // 同一审批会出现在相邻几次宽窗口导出里；完成时间是企微里最后一次动作的时刻，比它旧的行不能覆盖库内状态。
            // 接口给的就是审批当前的状态，不存在「旧导出」
            if (!row.Head.FromApi && current?.CompletedAtUtc is { } storedAt && row.Head.CompletedLocal is { } rowCompleted && WeComTimeParser.ToUtc(rowCompleted, tz) < storedAt)
            {
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, row.ExternalRecordId, row.Account,
                    $"库内记录较新（完成时间 {JcStack.Attendance.Timing.LocalTime.ToLocal(storedAt, tz):yyyy-MM-dd HH:mm:ss}），本行来自旧导出", ForceReport: true, SkipReason: ImportSkipReason.StaleExport));
                continue;
            }

            var status = ToStatus(row.Status);
            // 每次同步都会把窗口内的审批整批拉回来：状态与内容都没变的单记成更新，就会每次都重算这些人
            if (row.Head.FromApi && current != null && current.Status == status && SameContent(current, row, tz) && SameHeadText(current, row.Head) && SameDetailText(current, row))
            {
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, row.ExternalRecordId, row.Account, null, SkipReason: ImportSkipReason.NoChange));
                continue;
            }
            var statusNote = status == ImportedRequestStatus.Approved ? null : $"企微状态：{StatusText(status)}";
            if (status != ImportedRequestStatus.Approved && current != null)
            {
                // 明细以最后一次通过时的为准：撤销 / 驳回行只把状态与审批信息跟着写进去，
                // 完成时间也要跟上，后来的旧导出才会被上面的门槛挡住
                var target = current; var r = row; var wasApproved = current.Status == ImportedRequestStatus.Approved;
                // 接口没有撤销时刻，完成时间只是最后一个审批节点（通过那一刻）：不往后推，撤销前导出的「已通过」Excel 就能越过门槛把单恢复
                var noEarlierThan = wasApproved && row.Head.FromApi ? Clock.Now : (DateTime?)null;
                plan.Mutations.Add(() =>
                {
                    var storedAt = target.CompletedAtUtc;
                    target.SetStatus(status);
                    SetHead(target, r.Head, tz);
                    if (noEarlierThan is { } at) target.SetCompletedAt(Latest(storedAt, at));
                    // 接口行带的完成时间只是通过那一刻，比库里的旧：只改了文字的撤销单不能把门槛退回去
                    else if (r.Head.FromApi && target.CompletedAtUtc is { } incoming) target.SetCompletedAt(Latest(storedAt, incoming));
                    if (wasApproved) OnRevoke(target, plan);
                });
                plan.ToUpdate.Add(target);
                if (wasApproved) plan.TrackRange(rowFrom, rowTo);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, wasApproved ? ImportAction.Revoked : ImportAction.Updated, row.ExternalRecordId, row.Account, Join(statusNote, closedNote)));
                continue;
            }

            if (!employeeIds.TryGetValue(row.Account, out var employeeId))
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, row.ExternalRecordId, row.Account, "账号未绑定员工", SkipReason: ImportSkipReason.AccountNotBound)); continue; }
            var invalid = Validate(row);
            if (invalid != null) { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, row.ExternalRecordId, row.Account, invalid)); continue; }

            // 只有已通过的行进核算；新落库的驳回 / 审批中的行不改变任何一天的结果，不必重算。
            // 接口行只改了事由、审批意见这类显示文字时也不必重算
            var textOnly = row.Head.FromApi && current != null && current.Status == status && SameContent(current, row, tz);
            if (status == ImportedRequestStatus.Approved && !textOnly) plan.TrackRange(rowFrom, rowTo);
            if (current == null)
            {
                TRequest entity;
                try
                {
                    entity = NewEntity(GuidGenerator.Create(), employeeId, row, batchId);
                    entity.SetStatus(status);
                    Fill(entity, row, tz, plan);
                }
                catch (Volo.Abp.BusinessException ex)
                {
                    // 实体守卫（如结束早于开始）兜住解析器漏掉的情况：记为行失败，不让整批失败
                    plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, row.ExternalRecordId, row.Account, $"{ex.Code}: {ex.Data["Reason"]}"));
                    continue;
                }
                catch (ArgumentException ex)
                {
                    plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, row.ExternalRecordId, row.Account, ex.Message));
                    continue;
                }
                plan.ToInsert.Add(entity);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Created, row.ExternalRecordId, row.Account, Join(statusNote, closedNote)));
            }
            else
            {
                var target = current; var r = row;
                var previous = current.Status;
                // 审批中 → 已通过是正常流程；只有撤销或驳回过的单又变回通过才反常，要 HR 去企微核对
                var reapproved = previous is ImportedRequestStatus.Revoked or ImportedRequestStatus.Rejected;
                plan.Mutations.Add(() => { target.SetStatus(ImportedRequestStatus.Approved); Fill(target, r, tz, plan); });
                plan.ToUpdate.Add(target);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Updated, row.ExternalRecordId, row.Account,
                    reapproved ? Join($"状态由{StatusText(previous)}恢复为已通过，请核对企微", closedNote) : closedNote, ForceReport: reapproved));
            }
        }
        return plan;
    }

    public virtual async Task ApplyAsync(ImportPlan<TRequest> plan)
    {
        foreach (var m in plan.Mutations) m();
        if (plan.ToInsert.Count > 0) await Repository.InsertManyAsync(plan.ToInsert);
        if (plan.ToUpdate.Count > 0) await Repository.UpdateManyAsync(plan.ToUpdate);
        await ApplyExtrasAsync(plan);
    }

    private static ImportedRequestStatus ToStatus(WeComApprovalStatus status) => status switch
    {
        WeComApprovalStatus.Approved => ImportedRequestStatus.Approved,
        WeComApprovalStatus.Rejected => ImportedRequestStatus.Rejected,
        WeComApprovalStatus.Pending => ImportedRequestStatus.Pending,
        _ => ImportedRequestStatus.Revoked
    };

    private static string StatusText(ImportedRequestStatus status) => status switch
    {
        ImportedRequestStatus.Approved => "已通过",
        ImportedRequestStatus.Revoked => "已撤销",
        ImportedRequestStatus.Rejected => "已驳回",
        _ => "审批中"
    };

    private static DateTime Latest(DateTime? stored, DateTime at) => stored is { } s && s > at ? s : at;

    private static string? Join(string? first, string? second)
        => string.IsNullOrEmpty(first) ? second : string.IsNullOrEmpty(second) ? first : $"{first}；{second}";

    /// <summary>接口行的事由、备注、审批意见为空时保留库里已有的值，有值就覆盖。</summary>
    protected static void SetHead(TRequest entity, ApprovalHead head, TimeZoneInfo tz)
        => entity.SetApprovalInfo(
            head.SubmittedLocal.HasValue ? WeComTimeParser.ToUtc(head.SubmittedLocal.Value, tz) : null,
            head.CompletedLocal.HasValue ? WeComTimeParser.ToUtc(head.CompletedLocal.Value, tz) : null,
            Text(head.Reason, entity.Reason, head.FromApi), Text(head.Remark, entity.Remark, head.FromApi),
            Text(head.ApprovalComment, entity.ApprovalComment, head.FromApi));

    private static string? Text(string? incoming, string? stored, bool fromApi)
        => TextClip.Clip(Kept(incoming, stored, fromApi), AttendanceConsts.MaxRemarkLength);

    /// <summary>接口给不出的字段（接口行里为空）保留库里已有的值；Excel 行照写。</summary>
    protected static string? Kept(string? incoming, string? stored, bool fromApi) => fromApi && incoming == null ? stored : incoming;

    /// <summary>接口没给的文字不参与比较（写入时也保留库里的值），给了就按写入时的截断结果比。</summary>
    protected static bool SameText(string? incoming, string? stored, int maxLength = AttendanceConsts.MaxRemarkLength)
        => incoming == null || TextClip.Clip(incoming, maxLength) == stored;

    private static bool SameHeadText(TRequest current, ApprovalHead head)
        => SameText(head.Reason, current.Reason) && SameText(head.Remark, current.Remark) && SameText(head.ApprovalComment, current.ApprovalComment);

    protected static DateTime? ToUtc(DateTime? local, TimeZoneInfo tz) => local.HasValue ? WeComTimeParser.ToUtc(local.Value, tz) : null;
}
