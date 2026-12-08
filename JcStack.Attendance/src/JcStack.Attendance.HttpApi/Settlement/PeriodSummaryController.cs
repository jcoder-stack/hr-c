using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class PeriodSummaryController : AttendanceController, IPeriodSummaryAppService
{
    private readonly IPeriodSummaryAppService _service;
    public PeriodSummaryController(IPeriodSummaryAppService service) => _service = service;

    [HttpGet("{code}/summaries")] public Task<EmployeePeriodSummaryListResultDto> GetListAsync(string code, [FromQuery] GetPeriodSummaryListInput input) => _service.GetListAsync(code, input);
    [HttpGet("{code}/employees/{employeeId}")] public Task<EmployeePeriodViewDto> GetEmployeeAsync(string code, Guid employeeId) => _service.GetEmployeeAsync(code, employeeId);
    [HttpGet("{code}/employees/{employeeId}/wecom-records")] public Task<EmployeeWeComRecordsDto> GetEmployeeWeComRecordsAsync(string code, Guid employeeId) => _service.GetEmployeeWeComRecordsAsync(code, employeeId);
    [HttpGet("{code}/day-facts")] public Task<PagedResultDto<PeriodDayFactDto>> GetDayFactsAsync(string code, [FromQuery] GetPeriodDayFactsInput input) => _service.GetDayFactsAsync(code, input);
}
