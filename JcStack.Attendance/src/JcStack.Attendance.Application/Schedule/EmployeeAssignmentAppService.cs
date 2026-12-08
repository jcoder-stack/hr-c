using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Authorize(AttendancePermissions.Assignments.Default)]
public class EmployeeAssignmentAppService : AttendanceAppService, IEmployeeAssignmentAppService
{
    private readonly IEmployeeAssignmentRepository _repository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly AssignmentManager _manager;
    private readonly ScheduleRegenerationRequester _regeneration;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly AssignmentScenarioFinder _scenarios;

    public EmployeeAssignmentAppService(IEmployeeAssignmentRepository repository, IEmployeeRepository employeeRepository, IDepartmentRepository departmentRepository,
        IAttendanceGroupRepository groupRepository, AssignmentManager manager, ScheduleRegenerationRequester regeneration, ITenantTimeZoneProvider tenantTimeZone,
        AssignmentScenarioFinder scenarios)
    {
        _repository = repository;
        _employeeRepository = employeeRepository;
        _departmentRepository = departmentRepository;
        _groupRepository = groupRepository;
        _manager = manager;
        _regeneration = regeneration;
        _tenantTimeZone = tenantTimeZone;
        _scenarios = scenarios;
    }

    public virtual async Task<EmployeeAssignmentDto> GetAsync(Guid id)
        => await MapWithEmployeeNameAsync(await _repository.GetAsync(id));

    public virtual async Task<PagedResultDto<EmployeeAssignmentDto>> GetListAsync(GetEmployeeAssignmentListInput input)
    {
        var employeeIds = IntersectEmployeeScopes(await ResolveKeywordEmployeeIdsAsync(input.Filter), await ResolveDepartmentEmployeeIdsAsync(input.DepartmentId));
        var count = await _repository.GetCountAsync(input.EmployeeId, input.AttendanceGroupId, input.ActiveOn, employeeIds, input.Source);
        var items = await _repository.GetPagedListAsync(input.EmployeeId, input.AttendanceGroupId, input.ActiveOn, employeeIds, input.Source, input.SkipCount, input.MaxResultCount, input.Sorting);
        return new PagedResultDto<EmployeeAssignmentDto>(count, await MapWithEmployeeNamesAsync(items));
    }

    [Authorize(AttendancePermissions.Assignments.Create)]
    public virtual async Task<EmployeeAssignmentDto> CreateAsync(CreateEmployeeAssignmentDto input)
    {
        var group = await EnsureGroupActiveAsync(input.AttendanceGroupId);
        ValidateAnchorDate(group, input.EffectiveDate, input.AnchorDate);
        var assignment = await _manager.CreateAsync(CurrentTenant.Id, input.EmployeeId, input.AttendanceGroupId, input.EffectiveDate, input.ExpiryDate, AssignmentSource.Manual, null, input.AnchorDate);
        await _repository.InsertAsync(assignment);

        // 新分配影响该员工的排班；虽只涉及一人，逐日重新生成仍有成本，同步做会拖慢这次写请求，统一走异步入队
        await _regeneration.RequestAsync(new[] { assignment.EmployeeId }, assignment.EffectiveDate, assignment.ExpiryDate);
        return await MapWithEmployeeNameAsync(assignment);
    }

    [Authorize(AttendancePermissions.Assignments.Create)]
    public virtual async Task<ListResultDto<EmployeeAssignmentDto>> CreateBatchAsync(BatchCreateEmployeeAssignmentsDto input)
    {
        var plan = await PlanBatchAsync(input);
        if (plan.Rejected.Count > 0)
            throw new BusinessException(AttendanceErrorCodes.AssignmentOverlap).WithData("EmployeeId", plan.Rejected[0]);

        foreach (var assignment in plan.DeleteManual) await _repository.DeleteAsync(assignment, autoSave: false);
        foreach (var truncation in plan.TruncateManual) await _repository.UpdateAsync(truncation.Assignment.Close(truncation.NewExpiry), autoSave: false);
        foreach (var postponement in plan.PostponeManual) await _repository.UpdateAsync(postponement.Assignment.Postpone(postponement.NewEffective), autoSave: false);
        var inserted = plan.Create
            .Select(employeeId => new EmployeeAssignment(GuidGenerator.Create(), CurrentTenant.Id, employeeId, plan.AttendanceGroupId, plan.EffectiveDate, plan.ExpiryDate, AssignmentSource.Manual, null, input.AnchorDate))
            .ToList();
        // 后段仍属原导入批次：前段已留在批次里，回滚时两段得一起撤掉
        var tails = plan.SplitManual
            .Select(s => new EmployeeAssignment(GuidGenerator.Create(), CurrentTenant.Id, s.Original.EmployeeId, s.Original.AttendanceGroupId, s.EffectiveDate, s.ExpiryDate, AssignmentSource.Manual, null,
                s.Original.AnchorDate, s.Original.ImportBatchId))
            .ToList();
        await _repository.InsertManyAsync(inserted.Concat(tails), autoSave: false);

        // 只有新区间内的归属变了：截断、推迟与拆分都只让出与新区间重叠的那几天，区间外仍归原组、原基准日，排班不变
        await _regeneration.RequestAsync(plan.Create, plan.EffectiveDate, plan.ExpiryDate);
        return new ListResultDto<EmployeeAssignmentDto>(await MapWithEmployeeNamesAsync(inserted));
    }

    [Authorize(AttendancePermissions.Assignments.Create)]
    public virtual async Task<BatchAssignmentPlanDto> PreviewBatchAsync(BatchCreateEmployeeAssignmentsDto input)
        => await DescribeAsync(await PlanBatchAsync(input));

    /// <summary>预览与提交走同一条路：校验也一起走，否则预览会放过一批其实存不进去的分配。</summary>
    private async Task<BatchAssignmentPlan> PlanBatchAsync(BatchCreateEmployeeAssignmentsDto input)
    {
        var group = await EnsureGroupActiveAsync(input.AttendanceGroupId);
        ValidateAnchorDate(group, input.EffectiveDate, input.AnchorDate);
        var employeeIds = input.EmployeeIds.Distinct().ToList();

        // 批内员工数受 DTO 上限约束，一次区间查询即可换掉循环内逐人查库；区间与 Overlaps 校验用的一致，查回来的就是全部重叠项
        var overlapping = await _repository.GetListByEmployeesInRangeAsync(employeeIds, input.EffectiveDate, input.ExpiryDate ?? DateOnly.MaxValue);
        // 企微规则、花名册和标签/部门规则一样只是被新手工分配压住而非改动，预览里也要一并报出，否则 HR 看不到自己正在压掉系统给他定的组
        return BatchAssignmentPlanner.Plan(employeeIds, input.AttendanceGroupId, input.EffectiveDate, input.ExpiryDate, input.CloseExistingManual,
            overlapping.Where(a => a.Source == AssignmentSource.Manual).ToLookup(a => a.EmployeeId),
            overlapping.Where(a => a.Source.IsRuleGenerated() || a.Source.IsPerEmployeeGenerated()).ToLookup(a => a.EmployeeId));
    }

    public virtual async Task<ListResultDto<AssignmentScenarioItemDto>> GetScenarioListAsync(GetAssignmentScenarioListInput input)
        => new(await _scenarios.FindAsync(input));

    [Authorize(AttendancePermissions.Assignments.Update)]
    public virtual async Task<EmployeeAssignmentDto> UpdateAsync(Guid id, UpdateEmployeeAssignmentDto input)
    {
        var assignment = await _repository.GetAsync(id);
        EnsureEditable(assignment);
        // 只在真的把分配挪到新组时才校验目标组是否停用；原地修改一条已指向停用组的旧分配（改日期等）是在修数据，不应被拦
        var group = assignment.AttendanceGroupId != input.AttendanceGroupId
            ? await EnsureGroupActiveAsync(input.AttendanceGroupId)
            : await _groupRepository.GetAsync(input.AttendanceGroupId);
        if (!group.IsActive)
            await EnsureNotReachingIntoTheFutureAsync(assignment, input.ExpiryDate, group.Id);
        ValidateAnchorDate(group, input.EffectiveDate, input.AnchorDate);
        var previousEffective = assignment.EffectiveDate;
        var previousExpiry = assignment.ExpiryDate;
        assignment.SetGroup(input.AttendanceGroupId);
        assignment.SetPeriod(input.EffectiveDate, input.ExpiryDate);
        assignment.SetAnchorDate(input.AnchorDate);
        await _manager.EnsureNoOverlapAsync(assignment);
        await _repository.UpdateAsync(assignment);

        // 组、区间或基准日任一项变了都要重排；旧区间可能已不再受这条分配管辖，新旧区间的并集都要覆盖，否则旧区间的排班行会停留在改前的状态
        var from = previousEffective < assignment.EffectiveDate ? previousEffective : assignment.EffectiveDate;
        var to = ScheduleRegenerationRequester.LaterOrNull(previousExpiry, assignment.ExpiryDate);
        await _regeneration.RequestAsync(new[] { assignment.EmployeeId }, from, to);
        return await MapWithEmployeeNameAsync(assignment);
    }

    [Authorize(AttendancePermissions.Assignments.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        var assignment = await _repository.GetAsync(id);
        EnsureEditable(assignment);
        await _repository.DeleteAsync(assignment);

        // 删除后这段区间不再受该分配管辖，需要按剩余配置（其他分配或默认组）重新生成
        await _regeneration.RequestAsync(new[] { assignment.EmployeeId }, assignment.EffectiveDate, assignment.ExpiryDate);
    }

    /// <summary>企微规则分配由系统按企微所属规则与规则对应表生成，手工改了下次重新生成就会被覆盖；要纠正企微挂错的人，加一条手工分配压过它。</summary>
    private static void EnsureEditable(EmployeeAssignment assignment)
    {
        if (assignment.Source == AssignmentSource.WeComRule)
            throw new BusinessException(AttendanceErrorCodes.WeComRuleAssignmentReadOnly).WithData("AssignmentId", assignment.Id);
    }

    /// <summary>分配指向停用组等于给这个人排了一份永远生成不出来的班，创建或改组时一律拒绝。</summary>
    private async Task<AttendanceGroup> EnsureGroupActiveAsync(Guid groupId)
    {
        var group = await _groupRepository.GetAsync(groupId);
        if (!group.IsActive)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupInactive).WithData("AttendanceGroupId", groupId);
        return group;
    }

    /// <summary>把一条已经不覆盖今天及以后的分配改成覆盖今天及以后时，等于给停用组新添了在用分配，拒绝。</summary>
    private async Task EnsureNotReachingIntoTheFutureAsync(EmployeeAssignment assignment, DateOnly? newExpiry, Guid groupId)
    {
        // 组停用时只看了今天以后的分配，已过期的分配再往后延就绕过了这道门
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var storedReaches = !assignment.ExpiryDate.HasValue || assignment.ExpiryDate.Value >= today;
        var updatedReaches = !newExpiry.HasValue || newExpiry.Value >= today;
        if (updatedReaches && !storedReaches)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupInactive).WithData("AttendanceGroupId", groupId);
    }

    /// <summary>大小周与轮换的相位以周为单位，基准必须落在周一才有意义；周排没有相位，指定基准日无意义。
    /// 模式按分配生效那天在用的一版看：组可能从某天起换了模式，分配从哪天起就该按哪天的模式校验。</summary>
    private static void ValidateAnchorDate(AttendanceGroup group, DateOnly effectiveDate, DateOnly? anchorDate)
    {
        if (!anchorDate.HasValue) return;
        switch (group.AsOf(effectiveDate).WorkPattern.Type)
        {
            case WorkPatternType.AlternatingWeekly or WorkPatternType.Rotation when anchorDate.Value.DayOfWeek != DayOfWeek.Monday:
                throw new BusinessException(AttendanceErrorCodes.AssignmentAnchorNotMonday).WithData("AnchorDate", anchorDate.Value);
            case WorkPatternType.Weekly:
                throw new BusinessException(AttendanceErrorCodes.AssignmentAnchorNotApplicable).WithData("AttendanceGroupId", group.Id);
        }
    }

    /// <summary>部门筛选按员工现在所在的部门算，含子部门；null 表示没给部门、不过滤。</summary>
    private async Task<List<Guid>?> ResolveDepartmentEmployeeIdsAsync(Guid? departmentId)
        => departmentId is { } id
            ? (await _employeeRepository.GetListByDepartmentIdsAsync(await _departmentRepository.GetDescendantIdsAsync(id))).Select(e => e.Id).ToList()
            : null;

    /// <summary>计划只带 Id，逐条补上姓名、工号、部门名与组名，让使用者能读懂将要发生什么。</summary>
    private async Task<BatchAssignmentPlanDto> DescribeAsync(BatchAssignmentPlan plan)
    {
        var affected = plan.TruncateManual.Select(t => t.Assignment).Concat(plan.DeleteManual).Concat(plan.PostponeManual.Select(p => p.Assignment))
            .Concat(plan.SplitManual.Select(s => s.Original)).Concat(plan.OverrideRule).ToList();
        var employees = (await _employeeRepository.GetListByIdsAsync(
                plan.Create.Concat(plan.Rejected).Concat(affected.Select(a => a.EmployeeId)).Distinct().ToList(), includeDetails: true))
            .ToDictionary(e => e.Id);
        var departments = (await _departmentRepository.GetListAsync()).ToDictionary(d => d.Id);
        var groupNames = (await _groupRepository.GetListByIdsAsync(
                affected.Select(a => a.AttendanceGroupId).Append(plan.AttendanceGroupId).Distinct().ToList()))
            .ToDictionary(g => g.Id, g => g.Name);

        BatchAssignmentChangeDto Describe(Guid employeeId, Guid? assignmentId, Guid groupId, Guid? ruleId, DateOnly effectiveDate, DateOnly? expiryDate)
        {
            var employee = employees.GetValueOrDefault(employeeId);
            return new BatchAssignmentChangeDto
            {
                EmployeeId = employeeId,
                EmployeeName = employee?.Name,
                EmployeeNo = employee?.EmployeeNo,
                WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null,
                AssignmentId = assignmentId,
                AttendanceGroupId = groupId,
                AttendanceGroupName = groupNames.GetValueOrDefault(groupId),
                RuleId = ruleId,
                EffectiveDate = effectiveDate,
                ExpiryDate = expiryDate
            };
        }

        BatchAssignmentChangeDto DescribeAssignment(EmployeeAssignment a, DateOnly? expiryDate)
            => Describe(a.EmployeeId, a.Id, a.AttendanceGroupId, a.RuleId, a.EffectiveDate, expiryDate);

        BatchAssignmentChangeDto DescribeNew(Guid employeeId)
            => Describe(employeeId, null, plan.AttendanceGroupId, null, plan.EffectiveDate, plan.ExpiryDate);

        return new BatchAssignmentPlanDto
        {
            Create = plan.Create.Select(DescribeNew).ToList(),
            TruncateManual = plan.TruncateManual.Select(t => DescribeAssignment(t.Assignment, t.NewExpiry)).ToList(),
            DeleteManual = plan.DeleteManual.Select(a => DescribeAssignment(a, a.ExpiryDate)).ToList(),
            PostponeManual = plan.PostponeManual.Select(p => Describe(p.Assignment.EmployeeId, p.Assignment.Id, p.Assignment.AttendanceGroupId, null, p.NewEffective, p.Assignment.ExpiryDate)).ToList(),
            SplitManual = plan.SplitManual.Select(s => Describe(s.Original.EmployeeId, null, s.Original.AttendanceGroupId, null, s.EffectiveDate, s.ExpiryDate)).ToList(),
            OverrideRule = plan.OverrideRule.Select(a => DescribeAssignment(a, a.ExpiryDate)).ToList(),
            OverrideRuleEmployeeCount = plan.OverrideRuleEmployeeCount,
            Rejected = plan.Rejected.Select(DescribeNew).ToList()
        };
    }

    private async Task<EmployeeAssignmentDto> MapWithEmployeeNameAsync(EmployeeAssignment assignment)
        => (await MapWithEmployeeNamesAsync(new List<EmployeeAssignment> { assignment })).Single();

    private async Task<List<EmployeeAssignmentDto>> MapWithEmployeeNamesAsync(List<EmployeeAssignment> assignments)
    {
        var dtos = ObjectMapper.Map<List<EmployeeAssignment>, List<EmployeeAssignmentDto>>(assignments);
        var employees = (await _employeeRepository.GetListByIdsAsync(dtos.Select(x => x.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        foreach (var dto in dtos)
        {
            if (!employees.TryGetValue(dto.EmployeeId, out var employee)) continue;
            dto.EmployeeName = employee.Name;
            dto.WeComAccount = employee.FindExternalId(ExternalIdProvider.WeCom);
        }
        return dtos;
    }
}
