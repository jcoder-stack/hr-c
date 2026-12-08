using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Sync;

/// <summary>一次同步（OA 目录或企微考勤）的运行记录：计数加上需要 HR 处理的记录项。</summary>
public class SyncRun : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual SyncSource Source { get; private set; }
    public virtual SyncTrigger Trigger { get; private set; }
    public virtual SyncMode Mode { get; private set; }
    public virtual Guid? StartedBy { get; private set; }
    public virtual DateTime StartedAtUtc { get; private set; }
    public virtual DateTime? FinishedAtUtc { get; private set; }
    public virtual SyncRunStatus Status { get; private set; }
    public virtual string? FailureReason { get; private set; }
    /// <summary>整周期同步所针对的考勤周期编码；其他同步为 null。</summary>
    public virtual string? PeriodCode { get; private set; }
    /// <summary>整周期同步实际覆盖到的员工数。</summary>
    public virtual int CoveredEmployees { get; private set; }
    /// <summary>同步范围终点当天在册在职的员工数，与覆盖数对照看有没有漏人。</summary>
    public virtual int RosterActiveEmployees { get; private set; }

    public virtual int DepartmentsCreated { get; private set; }
    public virtual int DepartmentsUpdated { get; private set; }
    public virtual int DepartmentsNotInOa { get; private set; }
    public virtual int EmployeesCreated { get; private set; }
    public virtual int EmployeesUpdated { get; private set; }
    public virtual int EmployeesLinked { get; private set; }
    public virtual int EmployeesLeft { get; private set; }
    public virtual int EmployeesUnmatched { get; private set; }
    public virtual int OaPeopleUnmatched { get; private set; }
    public virtual int AccountsBound { get; private set; }
    public virtual int AccountsRebound { get; private set; }
    public virtual int AccountConflicts { get; private set; }
    /// <summary>员工登录账号的变动；上面三项 Account* 是企微账号绑定。</summary>
    public virtual int UserAccountsCreated { get; private set; }
    public virtual int UserAccountsDeactivated { get; private set; }
    public virtual int UserAccountsReactivated { get; private set; }

    public virtual int Members { get; private set; }
    public virtual int MembersMissing { get; private set; }
    public virtual int PunchesCreated { get; private set; }
    public virtual int PunchesStaged { get; private set; }
    public virtual int RuleDays { get; private set; }
    public virtual int ApprovalsCreated { get; private set; }
    public virtual int ApprovalsUpdated { get; private set; }
    public virtual int ApprovalsRevoked { get; private set; }
    public virtual int ApprovalsStaged { get; private set; }

    /// <summary>未加载时为 null，仓储按集合对账的前提。</summary>
    public virtual ICollection<SyncRunItem> Items { get; protected set; } = null!;

    protected SyncRun() { }

    public SyncRun(Guid id, Guid? tenantId, SyncSource source, SyncTrigger trigger, SyncMode mode, Guid? startedBy, DateTime startedAtUtc) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        Source = source;
        Trigger = trigger;
        Mode = mode;
        StartedBy = startedBy;
        StartedAtUtc = startedAtUtc;
        Status = SyncRunStatus.Running;
        Items = new List<SyncRunItem>();
    }

    public static SyncRun CreateQueued(Guid id, Guid? tenantId, string periodCode, Guid? startedBy, DateTime queuedAtUtc, SyncTrigger trigger = SyncTrigger.Manual)
    {
        var run = new SyncRun(id, tenantId, SyncSource.WeComAttendance, trigger, SyncMode.Apply, startedBy, queuedAtUtc);
        run.PeriodCode = Check.NotNullOrWhiteSpace(periodCode, nameof(periodCode), AttendanceConsts.PeriodCodeLength);
        run.Status = SyncRunStatus.Queued;
        return run;
    }

    /// <summary>排队的运行开始执行；开始时间改为真正开跑的时刻，排队时长不计入。</summary>
    public virtual void Start(DateTime startedAtUtc)
    {
        if (Status != SyncRunStatus.Queued)
            throw new InvalidOperationException($"只有排队中的同步可以开始，当前状态 {Status}");
        StartedAtUtc = startedAtUtc;
        Status = SyncRunStatus.Running;
    }

    public virtual void SetPeriodCounts(int covered, int rosterActive)
    {
        CoveredEmployees = covered;
        RosterActiveEmployees = rosterActive;
    }

    public virtual void AddItem(Guid itemId, SyncRunItemDraft draft)
        => Items.Add(new SyncRunItem(itemId, TenantId, Id, draft));

    /// <summary>有需要处理的记录项就算部分成功，让 HR 一眼看出还有事要处理；只供查看的明细不算。</summary>
    public virtual void Complete(DateTime finishedAtUtc, SyncRunCounts counts)
    {
        DepartmentsCreated = counts.DepartmentsCreated;
        DepartmentsUpdated = counts.DepartmentsUpdated;
        DepartmentsNotInOa = counts.DepartmentsNotInOa;
        EmployeesCreated = counts.EmployeesCreated;
        EmployeesUpdated = counts.EmployeesUpdated;
        EmployeesLinked = counts.EmployeesLinked;
        EmployeesLeft = counts.EmployeesLeft;
        EmployeesUnmatched = counts.EmployeesUnmatched;
        OaPeopleUnmatched = counts.OaPeopleUnmatched;
        AccountsBound = counts.AccountsBound;
        AccountsRebound = counts.AccountsRebound;
        AccountConflicts = counts.AccountConflicts;
        UserAccountsCreated = counts.UserAccountsCreated;
        UserAccountsDeactivated = counts.UserAccountsDeactivated;
        UserAccountsReactivated = counts.UserAccountsReactivated;
        Finish(finishedAtUtc);
    }

    /// <summary>企微考勤同步的收尾；状态判定同 <see cref="Complete"/>。</summary>
    public virtual void CompleteWeCom(DateTime finishedAtUtc, WeComSyncCounts counts)
    {
        Members = counts.Members;
        MembersMissing = counts.MembersMissing;
        PunchesCreated = counts.PunchesCreated;
        PunchesStaged = counts.PunchesStaged;
        RuleDays = counts.RuleDays;
        ApprovalsCreated = counts.ApprovalsCreated;
        ApprovalsUpdated = counts.ApprovalsUpdated;
        ApprovalsRevoked = counts.ApprovalsRevoked;
        ApprovalsStaged = counts.ApprovalsStaged;
        Finish(finishedAtUtc);
    }

    private void Finish(DateTime finishedAtUtc)
    {
        FinishedAtUtc = finishedAtUtc;
        Status = Items is not null && Items.Any(i => NeedsAttention(i.Type)) ? SyncRunStatus.PartiallySucceeded : SyncRunStatus.Succeeded;
    }

    public static bool NeedsAttention(SyncRunItemType type)
        => type is not (SyncRunItemType.Linked or SyncRunItemType.Created or SyncRunItemType.MarkedLeft
            or SyncRunItemType.AccountCreated or SyncRunItemType.AccountDeactivated or SyncRunItemType.AccountReactivated
            or SyncRunItemType.OtherPeriodNeedsRecalculation or SyncRunItemType.ApiPunchRemoved);

    /// <summary>失败原因来自下游异常，长度不受控，截断而不是让记录落库失败。</summary>
    public virtual void Fail(DateTime finishedAtUtc, string reason)
    {
        FinishedAtUtc = finishedAtUtc;
        Status = SyncRunStatus.Failed;
        FailureReason = TextClip.Clip(reason, AttendanceConsts.MaxRemarkLength);
    }
}
