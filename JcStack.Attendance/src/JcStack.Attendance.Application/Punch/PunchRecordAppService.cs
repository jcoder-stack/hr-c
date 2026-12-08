using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;
using Volo.Abp.Validation;

namespace JcStack.Attendance.Punch;

[Authorize(AttendancePermissions.Punches.Default)]
public class PunchRecordAppService : AttendanceAppService, IPunchRecordAppService
{
    private readonly IPunchRecordRepository _repository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly UnscheduledPunchFinder _unscheduled;
    private readonly OffScheduleReviewPresenter _reviews;

    public PunchRecordAppService(IPunchRecordRepository repository, IEmployeeRepository employeeRepository, ITenantTimeZoneProvider tenantTimeZone,
        IDepartmentRepository departmentRepository, UnscheduledPunchFinder unscheduled, OffScheduleReviewPresenter reviews)
    {
        _repository = repository; _employeeRepository = employeeRepository; _tenantTimeZone = tenantTimeZone;
        _departmentRepository = departmentRepository; _unscheduled = unscheduled; _reviews = reviews;
    }

    public virtual async Task<PagedResultDto<PunchRecordDto>> GetListAsync(GetPunchListInput input)
    {
        var tz = await _tenantTimeZone.GetAsync();
        var fromUtc = WeComTimeParser.ToUtc(input.From, TimeSpan.Zero, tz);
        var toUtc = WeComTimeParser.ToUtc(input.To.AddDays(1), TimeSpan.Zero, tz);
        var keywordEmployeeIds = await ResolveKeywordEmployeeIdsAsync(input.Filter);
        var count = await _repository.GetCountAsync(input.EmployeeId, fromUtc, toUtc, keywordEmployeeIds);
        var items = await _repository.GetPagedListAsync(input.EmployeeId, fromUtc, toUtc, keywordEmployeeIds, input.SkipCount, input.MaxResultCount, input.Sorting);
        return new PagedResultDto<PunchRecordDto>(count, await MapWithEmployeeNamesAsync(items));
    }

    public virtual async Task<ListResultDto<UnscheduledPunchDayDto>> GetUnscheduledListAsync(GetUnscheduledPunchesInput input)
    {
        var report = await _unscheduled.FindAsync(ValidDates(input.Dates), input.DepartmentId);
        var days = report.Days.Where(d => d.NeedsCheck).ToList();
        var reviews = await _reviews.CurrentAsync(days);
        return new ListResultDto<UnscheduledPunchDayDto>(days.Select(d => new UnscheduledPunchDayDto
        {
            Date = d.Date, EmployeeId = d.EmployeeId, EmployeeName = d.EmployeeName, WeComAccount = d.WeComAccount, Departments = d.Departments,
            AttendanceGroupName = d.GroupName, ScheduleKind = d.Schedule?.Kind,
            PunchCount = d.Unscheduled.Count, FirstPunchLocal = d.Unscheduled[0], LastPunchLocal = d.Unscheduled[^1], PunchTimesLocal = d.Unscheduled.ToList(),
            Review = reviews.GetValueOrDefault((d.EmployeeId, d.Date))
        }).ToList());
    }

    private static List<DateOnly> ValidDates(List<DateOnly>? input)
    {
        var dates = (input ?? new List<DateOnly>()).Distinct().Order().ToList();
        if (dates.Count == 0 || dates.Count > AttendanceConsts.MaxUnscheduledPunchDates)
            throw new AbpValidationException(new List<ValidationResult>
            {
                new($"日期要选 1 到 {AttendanceConsts.MaxUnscheduledPunchDates} 天", new[] { nameof(GetUnscheduledPunchesInput.Dates) })
            });
        return dates;
    }


    /// <summary>不限人的区间查询一页里会混着不同的人，姓名与企微账号只解析当前这一页。</summary>
    private async Task<List<PunchRecordDto>> MapWithEmployeeNamesAsync(List<PunchRecord> records)
    {
        var dtos = ObjectMapper.Map<List<PunchRecord>, List<PunchRecordDto>>(records);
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
