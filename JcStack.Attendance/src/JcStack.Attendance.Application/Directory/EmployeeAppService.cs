using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Authorize(AttendancePermissions.Employees.Default)]
public class EmployeeAppService : AttendanceAppService, IEmployeeAppService
{
    private readonly IEmployeeRepository _repository;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly EmployeeManager _manager;
    private readonly EmploymentChangeRescheduler _rescheduler;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceDayRepository _days;
    private readonly IClosedPeriodGuard _closedPeriods;

    public EmployeeAppService(IEmployeeRepository repository, IDepartmentRepository departmentRepository, EmployeeManager manager,
        EmploymentChangeRescheduler rescheduler, IEmployeeDayScheduleRepository schedules,
        IAttendanceDayRepository days, IClosedPeriodGuard closedPeriods)
    {
        _repository = repository;
        _departmentRepository = departmentRepository;
        _manager = manager;
        _rescheduler = rescheduler;
        _schedules = schedules;
        _days = days;
        _closedPeriods = closedPeriods;
    }

    public virtual async Task<EmployeeDto> GetAsync(Guid id)
        => await ToDtoAsync(await _repository.GetAsync(id));

    public virtual async Task<PagedResultDto<EmployeeDto>> GetListAsync(GetEmployeeListInput input)
    {
        var count = await _repository.GetCountAsync(input.Filter, input.DepartmentId, input.Status);
        var items = await _repository.GetPagedListAsync(input.Filter, input.DepartmentId, input.Status, input.SkipCount, input.MaxResultCount, input.Sorting, includeDetails: true);
        return new PagedResultDto<EmployeeDto>(count, await ToDtosAsync(items));
    }

    [Authorize(AttendancePermissions.Employees.Update)]
    public virtual async Task<EmployeeDto> UpdateAsync(Guid id, UpdateEmployeeDto input)
    {
        var employee = await _repository.GetAsync(id);
        await _manager.SetEmployeeNoAsync(employee, input.EmployeeNo);
        foreach (var ext in input.ExternalIds) await _manager.SetExternalIdAsync(employee, ext.Provider, ext.Value);
        await _repository.UpdateAsync(employee);
        return await ToDtoAsync(employee);
    }

    [Authorize(AttendancePermissions.Employees.Update)]
    public virtual async Task<EmployeeDto> SetPayTypeAsync(Guid id, SetEmployeePayTypeDto input)
    {
        var employee = await _repository.GetAsync(id);
        employee.SetPayType(input.PayType);
        await _repository.UpdateAsync(employee);
        return await ToDtoAsync(employee);
    }

    [Authorize(AttendancePermissions.Employees.Terminate)]
    public virtual async Task<TerminationPreviewDto> PreviewTerminationAsync(Guid id, DateOnly leaveDate)
    {
        // 员工不存在要报错，不能给出一份看起来「什么都不会变」的空预览
        await _repository.GetAsync(id);

        var preview = new TerminationPreviewDto();
        // 只看离职日之后：那才是会被移除的那一段；之前的排班与日结果不受登记离职日期影响
        var window = await _rescheduler.GetAffectedWindowAsync(leaveDate.AddDays(1));
        if (window == null) return preview;

        var closed = await _closedPeriods.GetClosedRangesAsync(window.Value.From, window.Value.To);
        foreach (var schedule in await _schedules.GetListAsync(id, window.Value.From, window.Value.To))
        {
            var closedPeriod = closed.FirstIntersecting(schedule.Date, schedule.Date);
            if (closedPeriod == null) { preview.SchedulesRemoved++; continue; }
            preview.ClosedDays++;
            if (!preview.ClosedPeriodCodes.Contains(closedPeriod.Code)) preview.ClosedPeriodCodes.Add(closedPeriod.Code);
        }

        foreach (var day in await _days.GetListAsync(id, window.Value.From, window.Value.To))
            if (day.Figures.AbsentMinutes > 0 && !closed.Covers(day.Date)) preview.AbsentDaysCleared++;

        return preview;
    }

    [Authorize(AttendancePermissions.Employees.Terminate)]
    public virtual async Task<EmployeeDto> TerminateAsync(Guid id, TerminateEmployeeDto input)
    {
        var employee = await _repository.GetAsync(id);
        // 幂等：OA 回写与 HR 手点可能落到同一个人同一天，再入队一次会白删一遍排班再原样生成回来
        if (employee.LeaveDate == input.LeaveDate && employee.Status == EmployeeStatus.Left && !employee.IsLeaveInferred)
            return await ToDtoAsync(employee);

        var change = EmploymentChange.Capture(employee, e => e.Terminate(input.LeaveDate));
        await _repository.UpdateAsync(employee);

        // 与导入流水线走同一条重排入口：两条写入路径各算各的区间，同一次离职登记会因入口不同改到不同的天
        await _rescheduler.RequestAsync(new[] { change });

        return await ToDtoAsync(employee);
    }

    [Authorize(AttendancePermissions.Employees.Terminate)]
    public virtual async Task<EmployeeDto> RehireAsync(Guid id, RehireEmployeeDto input)
    {
        var employee = await _repository.GetAsync(id);
        var change = EmploymentChange.Capture(employee, e => e.Rehire(input.HireDate));
        await _repository.UpdateAsync(employee);

        await _rescheduler.RequestAsync(new[] { change });

        return await ToDtoAsync(employee);
    }

    private async Task<EmployeeDto> ToDtoAsync(Employee employee) => (await ToDtosAsync(new[] { employee })).Single();

    private async Task<List<EmployeeDto>> ToDtosAsync(IReadOnlyCollection<Employee> employees)
    {
        var departments = (await _departmentRepository.GetListAsync()).ToDictionary(d => d.Id);
        return employees.Select(e =>
        {
            var dto = ObjectMapper.Map<Employee, EmployeeDto>(e);
            dto.Departments = e.DepartmentIdsInOrder()
                .Select(id => new EmployeeDepartmentDto { DepartmentId = id, Path = DepartmentPathText.Path(id, departments).ToList() })
                .ToList();
            dto.DepartmentName = DepartmentPathText.Join(e, departments);
            return dto;
        }).ToList();
    }
}
