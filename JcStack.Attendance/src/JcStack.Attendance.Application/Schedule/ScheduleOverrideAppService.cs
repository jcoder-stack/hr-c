using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Authorize(AttendancePermissions.Schedules.Default)]
public class ScheduleOverrideAppService : AttendanceAppService, IScheduleOverrideAppService
{
    private readonly IScheduleOverrideRepository _repository;
    private readonly IShiftRepository _shiftRepository;
    private readonly IAttendanceGroupRepository _groupRepository;
    private readonly IEmployeeAssignmentRepository _assignmentRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IAttendanceDayRepository _attendanceDayRepository;
    private readonly ScheduleManager _scheduleManager;
    private readonly CorrectionManager _correctionManager;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly ScheduleSwapChecker _swapChecker;

    public ScheduleOverrideAppService(IScheduleOverrideRepository repository, IShiftRepository shiftRepository, IAttendanceGroupRepository groupRepository,
        IEmployeeAssignmentRepository assignmentRepository, IEmployeeRepository employeeRepository, IAttendanceDayRepository attendanceDayRepository,
        ScheduleManager scheduleManager, CorrectionManager correctionManager, IClosedPeriodGuard closedPeriods, ScheduleSwapChecker swapChecker)
    {
        _swapChecker = swapChecker;
        _closedPeriods = closedPeriods;
        _correctionManager = correctionManager;
        _repository = repository;
        _shiftRepository = shiftRepository;
        _groupRepository = groupRepository;
        _assignmentRepository = assignmentRepository;
        _employeeRepository = employeeRepository;
        _attendanceDayRepository = attendanceDayRepository;
        _scheduleManager = scheduleManager;
    }

    public virtual async Task<PagedResultDto<ScheduleOverrideDto>> GetListAsync(GetScheduleOverrideListInput input)
    {
        var keywordEmployeeIds = await ResolveKeywordEmployeeIdsAsync(input.Filter);
        var count = await _repository.GetCountAsync(input.Scope, input.TargetId, input.From, input.To, keywordEmployeeIds);
        var items = await _repository.GetPagedListAsync(input.Scope, input.TargetId, input.From, input.To, keywordEmployeeIds, input.SkipCount, input.MaxResultCount, input.Sorting);
        return new PagedResultDto<ScheduleOverrideDto>(count, ObjectMapper.Map<List<ScheduleOverride>, List<ScheduleOverrideDto>>(items));
    }

    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task<ListResultDto<ScheduleOverrideDto>> CreateBatchAsync(BatchScheduleOverrideDto input)
    {
        var targets = await ValidateBatchAsync(input);

        var existingByKey = (await _repository.GetListInRangeAsync(targets, input.From, input.To))
            .ToDictionary(x => (x.Scope, x.TargetId, x.Date));

        var results = new List<ScheduleOverride>();
        var released = new List<Guid>();
        foreach (var targetId in targets)
            for (var date = input.From; date <= input.To; date = date.AddDays(1))
                results.Add(await UpsertAsync(existingByKey, released, input.Scope, targetId, date, input.Kind, input.ShiftId, input.Reason));

        await RegenerateAsync(input.Scope, targets, input.From, input.To);
        await _correctionManager.RevokeForRemovedSchedulesAsync(released, CurrentUser.Id);
        return new ListResultDto<ScheduleOverrideDto>(ObjectMapper.Map<List<ScheduleOverride>, List<ScheduleOverrideDto>>(results.OrderBy(x => x.TargetId).ThenBy(x => x.Date).ToList()));
    }

    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task<ListResultDto<ScheduleOverrideDto>> SwapAsync(SwapScheduleDaysDto input)
    {
        var employee = await _employeeRepository.GetAsync(input.EmployeeId);
        var check = await _swapChecker.CheckAsync(employee, input.WorkDate, input.RestDate);
        if (!check.Ok)
            throw new BusinessException(check.Problem switch
            {
                ScheduleSwapProblem.SameDay => AttendanceErrorCodes.ScheduleSwapSameDay,
                ScheduleSwapProblem.NotEmployed => AttendanceErrorCodes.ScheduleSwapNotEmployed,
                _ => AttendanceErrorCodes.ScheduleSwapNotOpposite
            }).WithData("Date", check.Date!.Value);
        if (input.ShiftId.HasValue && await _shiftRepository.FindAsync(input.ShiftId.Value) is null)
            throw new BusinessException(AttendanceErrorCodes.ShiftNotFound).WithData("ShiftId", input.ShiftId);

        // 调班是一对：哪一天写不进去都不能只落一半，封账日写了覆盖重排也会跳过，所以先拒绝
        await _closedPeriods.ThrowIfIntersectsAsync(input.WorkDate, input.WorkDate);
        await _closedPeriods.ThrowIfIntersectsAsync(input.RestDate, input.RestDate);
        var workDay = await _scheduleManager.PreviewOverridesAsync(ScheduleOverrideScope.Employee, new[] { input.EmployeeId },
            input.WorkDate, input.WorkDate, ScheduleOverrideKind.ScheduledWorkday, input.ShiftId);
        if (workDay.Any(d => d.Unresolved))
            throw new BusinessException(AttendanceErrorCodes.ScheduleOverrideShiftRequired).WithData("Date", input.WorkDate).WithData("EmployeeId", input.EmployeeId);

        var targets = new[] { input.EmployeeId };
        var existingByKey = (await _repository.GetListInRangeAsync(targets, Min(input.WorkDate, input.RestDate), Max(input.WorkDate, input.RestDate)))
            .Where(x => x.Date == input.WorkDate || x.Date == input.RestDate)
            .ToDictionary(x => (x.Scope, x.TargetId, x.Date));
        var released = new List<Guid>();
        var results = new List<ScheduleOverride>
        {
            await UpsertAsync(existingByKey, released, ScheduleOverrideScope.Employee, input.EmployeeId, input.WorkDate, ScheduleOverrideKind.ScheduledWorkday, input.ShiftId, input.Reason),
            await UpsertAsync(existingByKey, released, ScheduleOverrideScope.Employee, input.EmployeeId, input.RestDate, ScheduleOverrideKind.RestDay, null, input.Reason)
        };

        await RegenerateAsync(ScheduleOverrideScope.Employee, targets, input.WorkDate, input.WorkDate);
        await RegenerateAsync(ScheduleOverrideScope.Employee, targets, input.RestDate, input.RestDate);
        await _correctionManager.RevokeForRemovedSchedulesAsync(released, CurrentUser.Id);
        return new ListResultDto<ScheduleOverrideDto>(ObjectMapper.Map<List<ScheduleOverride>, List<ScheduleOverrideDto>>(results.OrderBy(x => x.Date).ToList()));
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private async Task<ScheduleOverride> UpsertAsync(Dictionary<(ScheduleOverrideScope, Guid, DateOnly), ScheduleOverride> existingByKey, List<Guid> released,
        ScheduleOverrideScope scope, Guid targetId, DateOnly date, ScheduleOverrideKind kind, Guid? shiftId, string? reason)
    {
        if (existingByKey.TryGetValue((scope, targetId, date), out var existing))
        {
            // HR 改排了以文员为准排上的班（不论改成什么）：这天的排班归 HR，那条选择失效，之后撤选择也不会删掉 HR 的覆盖
            if (existing.CorrectionId != null)
            {
                released.Add(existing.CorrectionId.Value);
                existing.ReleaseCorrection();
            }
            existing.Set(kind, shiftId, reason);
            await _repository.UpdateAsync(existing, autoSave: false);
            return existing;
        }

        var created = new ScheduleOverride(GuidGenerator.Create(), CurrentTenant.Id, scope, targetId, date, kind, shiftId, reason);
        await _repository.InsertAsync(created, autoSave: false);
        return created;
    }

    [Authorize(AttendancePermissions.Schedules.Default)]
    public virtual async Task<ScheduleOverridePlanDto> PreviewBatchAsync(BatchScheduleOverrideDto input)
    {
        var targets = await ValidateBatchAsync(input);
        var days = await _scheduleManager.PreviewOverridesAsync(input.Scope, targets, input.From, input.To, input.Kind, input.ShiftId);

        var employeeIds = days.Select(d => d.EmployeeId).Distinct().ToList();
        var employees = (await _employeeRepository.GetListByIdsAsync(employeeIds, includeDetails: true)).ToDictionary(e => e.Id);
        var calculated = (await _attendanceDayRepository.GetListByEmployeesAsync(employeeIds, input.From, input.To))
            .Select(d => (d.EmployeeId, d.Date)).ToHashSet();
        var shiftIds = days.SelectMany(d => new[] { d.FromShiftId, d.ToShiftId }).OfType<Guid>().Distinct().ToList();
        var shiftNames = (await _shiftRepository.GetListByIdsAsync(shiftIds)).ToDictionary(s => s.Id, s => s.Name);
        string? ShiftName(Guid? id) => id is { } shiftId ? shiftNames.GetValueOrDefault(shiftId) : null;

        var plan = new ScheduleOverridePlanDto { From = input.From, To = input.To, Employees = employeeIds.Count };
        foreach (var day in days)
        {
            var employee = employees.GetValueOrDefault(day.EmployeeId);
            plan.Days.Add(new ScheduleOverridePlanDayDto
            {
                EmployeeId = day.EmployeeId,
                EmployeeName = employee?.Name ?? string.Empty,
                WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                Date = day.Date,
                FromKind = day.FromKind, FromShiftName = ShiftName(day.FromShiftId),
                ToKind = day.ToKind, ToShiftName = ShiftName(day.ToShiftId),
                Changed = day.Changed, Closed = day.Closed, Unresolved = day.Unresolved,
                Calculated = calculated.Contains((day.EmployeeId, day.Date))
            });
        }
        plan.ChangedDays = plan.Days.Count(d => d.Changed);
        plan.ClosedDays = plan.Days.Count(d => d.Closed);
        plan.UnresolvedDays = plan.Days.Count(d => d.Unresolved);
        plan.UnchangedDays = plan.Days.Count - plan.ChangedDays - plan.ClosedDays - plan.UnresolvedDays;
        // 只有改了的日子才需要重算；没改的日子已有日结果也照旧有效
        plan.CalculatedDays = plan.Days.Count(d => d.Changed && d.Calculated);
        return plan;
    }

    /// <summary>写入与预览共用的范围与班次校验，返回去重后的目标。</summary>
    private async Task<List<Guid>> ValidateBatchAsync(BatchScheduleOverrideDto input)
    {
        if (input.To < input.From || input.To.DayNumber - input.From.DayNumber > 366)
            throw new BusinessException(AttendanceErrorCodes.ScheduleRangeTooLarge).WithData("From", input.From).WithData("To", input.To);

        var targets = input.TargetIds.Distinct().ToList();
        var days = input.To.DayNumber - input.From.DayNumber + 1;

        // 一次改班最多相当于 200 人一个月，再大应分批提交或改规则统一处理
        if (targets.Count * days > 6200)
            throw new BusinessException(AttendanceErrorCodes.ScheduleRangeTooLarge).WithData("Targets", targets.Count).WithData("Days", days);

        // 组覆盖写入会同步重排整个考勤组；更长的假期安排应走节假日日历，而非组覆盖
        if (input.Scope == ScheduleOverrideScope.AttendanceGroup && days > 92)
            throw new BusinessException(AttendanceErrorCodes.ScheduleRangeTooLarge).WithData("Days", days);

        if (input.Kind == ScheduleOverrideKind.ScheduledWorkday && input.ShiftId.HasValue
            && await _shiftRepository.FindAsync(input.ShiftId.Value) is null)
            throw new BusinessException(AttendanceErrorCodes.ShiftNotFound).WithData("ShiftId", input.ShiftId);

        if (input.Scope == ScheduleOverrideScope.AttendanceGroup && input.Kind == ScheduleOverrideKind.ScheduledWorkday && !input.ShiftId.HasValue)
            foreach (var groupId in targets)
                await EnsurePatternHasShiftAsync(groupId, input.From, input.To);

        return targets;
    }

    /// <summary>
    /// 组覆盖沿用模式班次时，区间内任一天模式为休息都会让生成时无班次可用，提前拒绝。
    /// 组内成员可能各自带分配基准日覆盖相位（同一天在组的默认相位与某成员的相位下可能一个休息一个上班），
    /// 所以除组自身基准外，还要核对该日在该组生效的分配各自不同的基准日——只取当天实际生效（<see cref="EmployeeAssignment.IsActiveOn"/>）的那些，
    /// 与生成器 <see cref="ScheduleGenerator.Resolve"/> 选相位时的口径一致，已过期/未生效的分配不得参与判断。
    /// 组自身基准始终检查：租户默认组托底、在该组没有任何分配行的员工，走的正是组自身基准，无法从分配表里发现这类员工。
    /// </summary>
    private async Task EnsurePatternHasShiftAsync(Guid groupId, DateOnly from, DateOnly to)
    {
        var group = await _groupRepository.GetAsync(groupId);
        var assignments = await _assignmentRepository.GetListByGroupInRangeAsync(groupId, from, to);

        for (var date = from; date <= to; date = date.AddDays(1))
        {
            var pattern = group.AsOf(date).WorkPattern;
            if (pattern.ShiftIdOn(date) == null)
                throw new BusinessException(AttendanceErrorCodes.ScheduleOverrideShiftRequired).WithData("Date", date);

            var activeAnchors = assignments.Where(a => a.IsActiveOn(date) && a.AnchorDate.HasValue)
                .GroupBy(a => a.AnchorDate!.Value)
                .Select(g => (Anchor: g.Key, EmployeeId: g.First().EmployeeId));

            foreach (var (anchor, employeeId) in activeAnchors)
                if (pattern.ShiftIdOn(date, anchor) == null)
                    throw new BusinessException(AttendanceErrorCodes.ScheduleOverrideShiftRequired).WithData("Date", date).WithData("EmployeeId", employeeId);
        }
    }

    /// <summary>覆盖改完立刻重排受影响的人与日期段，排班表刷新即见结果；组覆盖影响面不确定，按全员重排该段。</summary>
    private async Task RegenerateAsync(ScheduleOverrideScope scope, IReadOnlyCollection<Guid> targets, DateOnly from, DateOnly to)
    {
        await CurrentUnitOfWork!.SaveChangesAsync();   // 生成器从仓储读覆盖，未刷盘的插入看不到
        await _scheduleManager.GenerateAsync(scope == ScheduleOverrideScope.Employee ? targets : null, from, to);
    }

    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task DeleteAsync(Guid id)
    {
        var item = await _repository.GetAsync(id);
        var scope = item.Scope;
        var targetId = item.TargetId;
        var date = item.Date;
        await _repository.DeleteAsync(item);
        await RegenerateAsync(scope, new[] { targetId }, date, date);
        await _correctionManager.RevokeForRemovedSchedulesAsync(LinkedCorrections(new[] { item }), CurrentUser.Id);
    }

    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task DeleteRangeAsync(ScheduleOverrideScope scope, Guid targetId, DateOnly from, DateOnly to)
    {
        if (to < from || to.DayNumber - from.DayNumber > AttendanceConsts.MaxScheduleRangeDays)
            throw new BusinessException(AttendanceErrorCodes.ScheduleRangeTooLarge).WithData("From", from).WithData("To", to);

        var items = (await _repository.GetListInRangeAsync(new[] { targetId }, from, to)).Where(x => x.Scope == scope).ToList();
        await _repository.DeleteManyAsync(items);
        await RegenerateAsync(scope, new[] { targetId }, from, to);
        await _correctionManager.RevokeForRemovedSchedulesAsync(LinkedCorrections(items), CurrentUser.Id);
    }

    private static IEnumerable<Guid> LinkedCorrections(IEnumerable<ScheduleOverride> items) => items.Where(x => x.CorrectionId.HasValue).Select(x => x.CorrectionId!.Value);
}
