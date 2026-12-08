using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

public class Employee : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string? EmployeeNo { get; private set; }
    public virtual string Name { get; private set; } = null!;
    public virtual string? Title { get; private set; }
    public virtual DateOnly? HireDate { get; private set; }
    public virtual DateOnly? LeaveDate { get; private set; }
    public virtual EmployeeStatus Status { get; private set; }
    /// <summary>最近一次出现在企微在职花名册的日期：在册即在职，早于这一天的离职记录属于上一段任职。</summary>
    public virtual DateOnly? RosterSeenOn { get; private set; }
    /// <summary>此人出现过的最新一份 HR 花名册月份：补导更早月份时据此判断最新花名册是否仍把他列为在职。</summary>
    public virtual DateOnly? LastRosterMonth { get; private set; }
    public virtual ICollection<EmployeeExternalId> ExternalIds { get; protected set; } = null!;
    /// <summary>员工归属的全部部门，企微导出顺序；不存在「主部门」概念。</summary>
    public virtual ICollection<EmployeeDepartment> Departments { get; protected set; } = null!;
    private readonly List<EmploymentSpan> _employments = new();
    /// <summary>全部任职区间，按时间先后，至少一段。`HireDate`、`LeaveDate` 是最后一段的投影，只随这里一起改。</summary>
    public virtual IReadOnlyList<EmploymentSpan> Employments => Ordered();
    /// <summary>第一段的入职日期：规则分配从这天起才有意义，之后离职空档里的日子由 <see cref="IsActiveOn"/> 排除。</summary>
    public virtual DateOnly? FirstHireDate => Ordered()[0].HireDate;
    /// <summary>每段的入职日期，供入职当天豁免。</summary>
    public virtual IReadOnlyList<DateOnly> HireDates => Ordered().Where(s => s.HireDate.HasValue).Select(s => s.HireDate!.Value).ToList();
    /// <summary>每段的离职日期（最后工作日），供离职当天豁免。</summary>
    public virtual IReadOnlyList<DateOnly> LeaveDates => Ordered().Where(s => s.LeaveDate.HasValue).Select(s => s.LeaveDate!.Value).ToList();
    /// <summary>当前段的离职日期是按企微打卡接口查不到这个账号（301023）推断的，记发现当天，还没有花名册或 HR 确认。</summary>
    public virtual bool IsLeaveInferred { get; private set; }
    /// <summary>发现企微打卡接口查不到账号的日子。花名册或 HR 恢复在职后仍保留，接口又查得到才清掉，避免每次同步又标一遍。</summary>
    public virtual DateOnly? WeComGoneOn { get; private set; }
    /// <summary>企微导出里的「所属规则 / 班次」快照，仅供管理员对照；排班与核算不读取。</summary>
    public virtual string? ExternalGroupName { get; private set; }
    public virtual string? ExternalShiftText { get; private set; }
    /// <summary>HR 花名册的档案编号。HR 录入存在重复、也会重新编号，只作记录，不校验唯一，也不用来识别同一人。</summary>
    public virtual string? ArchiveNo { get; private set; }
    public virtual string? Gender { get; private set; }
    /// <summary>职级，如「职员」「主管级」。</summary>
    public virtual string? Grade { get; private set; }
    /// <summary>工厂与部门不是上下级（同一部门跨多个工厂），只作员工属性保存。</summary>
    public virtual string? Factory { get; private set; }
    /// <summary>最新一版花名册上的考勤组原文，仅供显示；分配以按月生成的花名册分配为准。</summary>
    public virtual string? RosterGroupName { get; private set; }

    /// <summary>计薪方式，花名册导入与人工调整都写它，以最后一次写入为准；null 表示未标记，月报里留在月薪考勤统计。</summary>
    public virtual PayType? PayType { get; private set; }
    /// <summary>劳动关系主体（签合同的公司），来自花名册，仅作记录。</summary>
    public virtual string? LaborEntity { get; private set; }

    protected Employee() { }

    public Employee(Guid id, Guid? tenantId, string name) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        SetName(name);
        Status = EmployeeStatus.Active;
        // 新员工先有一段日期都空的在职段，入离职日期随后由领域方法写入；「至少一段」从出生起成立
        _employments.Add(new EmploymentSpan(null, null));
        ExternalIds = new List<EmployeeExternalId>();
        Departments = new List<EmployeeDepartment>();
    }

    public virtual Employee SetName(string name)
    {
        Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength);
        return this;
    }

    public virtual Employee SetEmployeeNo(string? employeeNo)
    {
        // 空白等于没填：写成空串会占住唯一索引，第二个没填工号的员工就存不进去
        EmployeeNo = string.IsNullOrWhiteSpace(employeeNo) ? null : Check.Length(employeeNo, nameof(employeeNo), AttendanceConsts.MaxCodeLength);
        return this;
    }

    public virtual Employee SetDepartment(Guid? departmentId, string? departmentName, Func<Guid> newId)
        => SetDepartments(departmentId is { } id ? new[] { (id, departmentName ?? "") } : Array.Empty<(Guid Id, string Name)>(), newId);

    public virtual IReadOnlyList<Guid> DepartmentIdsInOrder()
        => Departments.OrderBy(d => d.Order).Select(d => d.DepartmentId).ToList();

    /// <summary>整体替换部门归属，顺序即企微导出的先后；不存在「主部门」概念，第一个只用于显示排序。</summary>
    public virtual Employee SetDepartments(IReadOnlyList<(Guid Id, string Name)> departments, Func<Guid> newId)
    {
        var distinct = departments.DistinctBy(d => d.Id).ToList();
        // 留下的部门沿用原行只改顺序：整组删了重插会让每次改姓名、职务都重写全部部门行
        foreach (var left in Departments.Where(d => distinct.All(x => x.Id != d.DepartmentId)).ToList())
            Departments.Remove(left);
        for (var i = 0; i < distinct.Count; i++)
        {
            var existing = Departments.FirstOrDefault(d => d.DepartmentId == distinct[i].Id);
            if (existing != null) existing.SetOrder(i);
            else Departments.Add(new EmployeeDepartment(newId(), TenantId, Id, distinct[i].Id, i));
        }
        return this;
    }

    public virtual Employee SetTitle(string? title)
    {
        Title = Check.Length(title, nameof(title), AttendanceConsts.MaxNameLength);
        return this;
    }

    // EF 按任意顺序装载集合，读写都先排序；第一段入职日期为空时排在最前
    private List<EmploymentSpan> Ordered() => _employments.OrderBy(s => s.HireDate ?? DateOnly.MinValue).ToList();

    private void ReplaceSpans(List<EmploymentSpan> spans)
    {
        _employments.Clear();
        _employments.AddRange(spans);
        HireDate = spans[^1].HireDate;
        LeaveDate = spans[^1].LeaveDate;
    }

    /// <summary>更正当前段的入职日期，离职日期与在职状态不动。</summary>
    public virtual Employee CorrectHireDate(DateOnly? hireDate)
    {
        var spans = Ordered();
        var current = spans[^1];
        if (hireDate is { } hire && current.LeaveDate is { } leave && hire > leave)
            throw new BusinessException(AttendanceErrorCodes.EmployeeDatesInvalid).WithData("HireDate", hire).WithData("LeaveDate", leave);
        if (spans.Count > 1)
        {
            var previousLeave = spans[^2].LeaveDate!.Value;
            // 入职日期为空只允许出现在第一段：后一段没有入职日期，就分不清它从哪天接上
            if (hireDate is not { } h || h <= previousLeave)
                throw new BusinessException(AttendanceErrorCodes.EmploymentSpansOverlap)
                    .WithData("Detail", $"入职日期 {hireDate?.ToString("yyyy-MM-dd") ?? "空"} 须晚于上一段离职日期 {previousLeave:yyyy-MM-dd}");
        }
        spans[^1] = new EmploymentSpan(hireDate, current.LeaveDate);
        ReplaceSpans(spans);
        return this;
    }

    public virtual Employee MarkSeenInRoster(DateOnly date)
    {
        RosterSeenOn = date;
        return this;
    }

    public virtual Employee MarkOnRosterMonth(DateOnly month)
    {
        if (LastRosterMonth == null || month > LastRosterMonth) LastRosterMonth = month;
        return this;
    }

    /// <summary>返聘：追加一段新任职，之前的任职保留。</summary>
    public virtual Employee Rehire(DateOnly hireDate)
    {
        if (Status != EmployeeStatus.Left) throw new BusinessException(AttendanceErrorCodes.EmployeeNotLeft);
        var spans = Ordered();
        if (spans[^1].LeaveDate is { } leave)
        {
            if (hireDate <= leave)
                throw new BusinessException(AttendanceErrorCodes.EmployeeRehireDateNotAfterLeave).WithData("LeaveDate", leave.ToString("yyyy-MM-dd"));
            spans.Add(new EmploymentSpan(hireDate, null));
        }
        else
        {
            // 存量「离职无日期」：不知道上一段哪天结束，接不出两段，只能把当前段改成从返聘日起
            spans[^1] = new EmploymentSpan(hireDate, null);
        }
        ReplaceSpans(spans);
        Status = EmployeeStatus.Active;
        IsLeaveInferred = false;
        return this;
    }

    /// <summary>结束当前段；当前段已结束时就是更正离职日期。离职必须带日期：没有日期的「离职」会让所有日期都判为不在职。</summary>
    public virtual Employee Terminate(DateOnly leaveDate)
    {
        var spans = Ordered();
        // 入职晚于离职会让这一段为空，这名员工从此一天排班都没有，且无从察觉
        if (spans[^1].HireDate is { } hire && hire > leaveDate)
            throw new BusinessException(AttendanceErrorCodes.EmployeeDatesInvalid).WithData("HireDate", hire).WithData("LeaveDate", leaveDate);
        spans[^1] = new EmploymentSpan(spans[^1].HireDate, leaveDate);
        ReplaceSpans(spans);
        Status = EmployeeStatus.Left;
        IsLeaveInferred = false;
        return this;
    }

    /// <summary>企微打卡接口查不到账号：先按推断日期离职，等花名册或 HR 给出准确日期。</summary>
    public virtual Employee TerminateByWeCom(DateOnly leaveDate, DateOnly detectedOn)
    {
        Terminate(leaveDate);
        IsLeaveInferred = true;
        WeComGoneOn = detectedOn;
        return this;
    }

    /// <summary>企微打卡接口又查得到账号：推断的离职撤销，已由花名册或 HR 确认的离职不动。返回是否撤销了离职。</summary>
    public virtual bool SeenInWeCom()
    {
        WeComGoneOn = null;
        if (!IsLeaveInferred) return false;
        ReopenEmployment();
        return true;
    }

    /// <summary>撤销当前段的离职：离职登记错了或被撤回。存量「离职无日期」的人也走这里恢复在职。</summary>
    public virtual Employee ReopenEmployment()
    {
        var spans = Ordered();
        if (Status == EmployeeStatus.Active && spans[^1].LeaveDate == null) throw new BusinessException(AttendanceErrorCodes.EmploymentNotEnded);
        spans[^1] = new EmploymentSpan(spans[^1].HireDate, null);
        ReplaceSpans(spans);
        Status = EmployeeStatus.Active;
        IsLeaveInferred = false;
        return this;
    }

    /// <summary>补导旧月份时，在第一段之前补一段已结束的任职。</summary>
    public virtual Employee AddEarlierSpan(DateOnly hireDate, DateOnly leaveDate)
    {
        if (hireDate > leaveDate)
            throw new BusinessException(AttendanceErrorCodes.EmployeeDatesInvalid).WithData("HireDate", hireDate).WithData("LeaveDate", leaveDate);
        var spans = Ordered();
        if (spans[0].HireDate is not { } firstHire || leaveDate >= firstHire)
            throw new BusinessException(AttendanceErrorCodes.EmploymentSpansOverlap)
                .WithData("Detail", $"离职日期 {leaveDate:yyyy-MM-dd} 须早于现有第一段入职日期 {spans[0].HireDate?.ToString("yyyy-MM-dd") ?? "空"}");
        spans.Insert(0, new EmploymentSpan(hireDate, leaveDate));
        ReplaceSpans(spans);
        return this;
    }

    public virtual Employee SetExternalSnapshot(string? groupName, string? shiftText)
    {
        ExternalGroupName = Check.Length(groupName, nameof(groupName), AttendanceConsts.MaxExternalGroupNameLength);
        ExternalShiftText = Check.Length(shiftText, nameof(shiftText), AttendanceConsts.MaxExternalShiftTextLength);
        return this;
    }

    public virtual Employee SetRosterProfile(string? archiveNo, string? gender, string? grade, string? factory, string? rosterGroupName)
    {
        // 花名册缺档案号时不清掉已有的：档案号只做记录，空着只是 HR 没填
        ArchiveNo = archiveNo is null ? ArchiveNo : Check.Length(archiveNo.Trim(), nameof(archiveNo), AttendanceConsts.MaxCodeLength);
        Gender = Check.Length(gender, nameof(gender), AttendanceConsts.MaxCodeLength);
        Grade = Check.Length(grade, nameof(grade), AttendanceConsts.MaxNameLength);
        Factory = Check.Length(factory, nameof(factory), AttendanceConsts.MaxNameLength);
        RosterGroupName = Check.Length(rosterGroupName, nameof(rosterGroupName), AttendanceConsts.MaxExternalGroupNameLength);
        return this;
    }

    public virtual Employee SetPayType(PayType? value)
    {
        PayType = value;
        return this;
    }

    public virtual Employee SetLaborEntity(string? value)
    {
        LaborEntity = Check.Length(value, nameof(value), AttendanceConsts.MaxNameLength);
        return this;
    }

    /// <summary>同一 Provider 只保留一条：再次添加同 Provider 视为更新。</summary>
    public virtual Employee AddOrUpdateExternalId(Guid externalIdEntityId, ExternalIdProvider provider, string value,
        ExternalIdBindingSource source = ExternalIdBindingSource.Legacy, string? matchedName = null,
        DateTime? boundAt = null, Guid? boundBy = null)
    {
        var existing = ExternalIds.FirstOrDefault(x => x.Provider == provider);
        if (existing != null) ExternalIds.Remove(existing);
        // 换了账号就要重新判断；推断离职的人留着，接口查得到新账号时一并撤销
        if (provider == ExternalIdProvider.WeCom && existing?.Value != value && !IsLeaveInferred) WeComGoneOn = null;
        ExternalIds.Add(new EmployeeExternalId(externalIdEntityId, TenantId, Id, provider, value, source, matchedName, boundAt, boundBy));
        return this;
    }

    /// <summary>解绑；返回被移除的账号值供调用方记录，Provider 不存在时返回 null。</summary>
    public virtual string? RemoveExternalId(ExternalIdProvider provider)
    {
        var existing = ExternalIds.FirstOrDefault(x => x.Provider == provider);
        if (existing == null) return null;
        ExternalIds.Remove(existing);
        return existing.Value;
    }

    /// <summary>员工须连同 <see cref="ExternalIds"/> 一起加载（仓储 includeDetails），否则拿不到账号。</summary>
    public virtual string? FindExternalId(ExternalIdProvider provider)
        => ExternalIds.FirstOrDefault(x => x.Provider == provider)?.Value;

    /// <summary>实际算作在职的区间：<see cref="Employments"/> 去掉状态已离职却没有离职日期的那一段——存量「离职无日期」的行不在职，
    /// 由配置巡检报出。覆盖情况一律以它为准。</summary>
    public virtual IReadOnlyList<EmploymentSpan> ActiveSpans
        => Ordered().Where(s => s.LeaveDate != null || Status == EmployeeStatus.Active).ToList();

    /// <summary>某天落在任一段实际在职的区间内即在职。</summary>
    public virtual bool IsActiveOn(DateOnly date) => ActiveSpans.Any(s => s.Covers(date));

    /// <summary>这天已离职：不在任一段在职区间内，且在某段的离职日之后。首次入职前的日子不算。</summary>
    public virtual bool HasLeftBy(DateOnly date) => !IsActiveOn(date) && ActiveSpans.Any(s => s.LeaveDate < date);

    /// <summary>任一段与 [<paramref name="from"/>, <paramref name="to"/>] 相交。</summary>
    public virtual bool IsEmployedDuring(DateOnly from, DateOnly to)
        => Ordered().Any(s => (s.HireDate == null || s.HireDate <= to) && (s.LeaveDate == null || s.LeaveDate >= from));
}
