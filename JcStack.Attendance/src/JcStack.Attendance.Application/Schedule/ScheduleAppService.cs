using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Schedule;

[Authorize(AttendancePermissions.Schedules.Default)]
public class ScheduleAppService : AttendanceAppService, IScheduleAppService
{
    private readonly ScheduleManager _manager;
    private readonly IEmployeeDayScheduleRepository _repository;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IScheduleOverrideRepository _overrides;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IBackgroundJobManager _jobs;

    public ScheduleAppService(
        ScheduleManager manager,
        IEmployeeDayScheduleRepository repository,
        IEmployeeRepository employees,
        IDepartmentRepository departments,
        IScheduleOverrideRepository overrides,
        ITenantTimeZoneProvider tenantTimeZone,
        IAttendancePeriodRepository periods,
        IBackgroundJobManager jobs)
    {
        _manager = manager;
        _repository = repository;
        _employees = employees;
        _departments = departments;
        _overrides = overrides;
        _tenantTimeZone = tenantTimeZone;
        _periods = periods;
        _jobs = jobs;
    }

    [Authorize(AttendancePermissions.Schedules.Generate)]
    public virtual async Task<GenerateScheduleResultDto> GenerateAsync(GenerateScheduleInput input)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var horizon = await SettingProvider.GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths);
        var from = input.From ?? today.AddMonths(-1);
        var to = input.To ?? today.AddMonths(horizon);

        var result = await _manager.GenerateAsync(input.EmployeeIds.Count > 0 ? input.EmployeeIds : null, from, to);

        // 重新排班是 HR 消解 ScheduleBlocked / ScheduleStale / NoSchedule 的唯一动作，重叠的每个周期都要重新巡检
        foreach (var period in await _periods.GetListAsync(from, to))
        {
            await _jobs.EnqueueAsync(new InspectPeriodArgs(CurrentTenant.Id, period.Code));
        }

        return new GenerateScheduleResultDto
        {
            EmployeesProcessed = result.EmployeesProcessed,
            DaysWritten = result.DaysWritten,
            DaysChanged = result.DaysChanged,
            DaysRemoved = result.DaysRemoved,
            DaysSkipped = result.DaysSkipped,
            EmptyDefaultCalendarYears = result.EmptyDefaultCalendarYears.ToList()
        };
    }

    public virtual async Task<ListResultDto<EmployeeDayScheduleDto>> GetListAsync(GetScheduleListInput input)
    {
        var items = await _repository.GetListAsync(input.EmployeeId, input.From, input.To);
        return new ListResultDto<EmployeeDayScheduleDto>(ObjectMapper.Map<List<EmployeeDaySchedule>, List<EmployeeDayScheduleDto>>(items));
    }

    public virtual async Task<ListResultDto<EmployeeDayScheduleDto>> GetGroupListAsync(GetGroupScheduleInput input)
    {
        var items = await _repository.GetListByGroupAsync(input.AttendanceGroupId, input.From, input.To);
        return new ListResultDto<EmployeeDayScheduleDto>(ObjectMapper.Map<List<EmployeeDaySchedule>, List<EmployeeDayScheduleDto>>(items));
    }

    public virtual async Task<RosterDto> GetRosterAsync(GetRosterInput input)
    {
        // 排班表一屏最多两个月；再长就该按人查
        if (input.To < input.From || input.To.DayNumber - input.From.DayNumber + 1 > AttendanceConsts.MaxRecalculationDays)
            throw new BusinessException(AttendanceErrorCodes.RosterRangeTooLarge).WithData("From", input.From).WithData("To", input.To);
        if (!input.DepartmentId.HasValue && input.EmployeeIds.Count == 0 && string.IsNullOrWhiteSpace(input.Filter))
            throw new BusinessException(AttendanceErrorCodes.RosterTargetRequired);

        var employees = input.EmployeeIds.Count > 0
            ? await _employees.GetListByIdsAsync(input.EmployeeIds)
            : await _employees.GetListEmployedSinceAsync(input.DepartmentId, input.Filter, input.From, 500);
        var ids = employees.Select(e => e.Id).ToList();
        var days = await _repository.GetListByEmployeesAsync(ids, input.From, input.To);
        var overrides = (await _overrides.GetListInRangeAsync(ids, input.From, input.To)).Where(o => o.Scope == ScheduleOverrideScope.Employee).ToList();
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);

        return new RosterDto
        {
            Employees = employees.Select(e => new RosterEmployeeDto
            {
                Id = e.Id, Name = e.Name, EmployeeNo = e.EmployeeNo, DepartmentName = DepartmentPathText.Join(e, departments),
                InactiveDates = Enumerable.Range(0, input.To.DayNumber - input.From.DayNumber + 1).Select(input.From.AddDays).Where(d => !e.IsActiveOn(d)).ToList()
            }).ToList(),
            Days = ObjectMapper.Map<List<EmployeeDaySchedule>, List<EmployeeDayScheduleDto>>(days),
            Overrides = ObjectMapper.Map<List<ScheduleOverride>, List<ScheduleOverrideDto>>(overrides)
        };
    }

    public virtual async Task<EmployeeDayScheduleDto?> ResolveAsync(Guid employeeId, DateOnly date)
    {
        var decision = await _manager.ResolveAsync(employeeId, date);
        if (decision == null) return null;

        // 即时计算未落库：Id 为空、Version 为 0，区别于已物化的排班行
        return new EmployeeDayScheduleDto
        {
            Id = Guid.Empty,
            EmployeeId = employeeId,
            Date = date,
            Kind = decision.Kind,
            AttendanceGroupId = decision.AttendanceGroupId,
            ShiftId = decision.ShiftId,
            WindowStartUtc = decision.WindowStartUtc,
            WindowEndUtc = decision.WindowEndUtc,
            AssignmentSource = decision.AssignmentSource,
            DecidedBy = decision.DecidedBy,
            Version = 0
        };
    }
}
