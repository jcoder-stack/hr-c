using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/issues")]
public class IssueController : AttendanceController, IIssueAppService
{
    private readonly IIssueAppService _service;
    public IssueController(IIssueAppService service) => _service = service;

    [HttpGet] public Task<PagedResultDto<IssueDto>> GetListAsync([FromQuery] GetIssueListInput input) => _service.GetListAsync(input);

    [HttpGet("by-employee")] public Task<PagedResultDto<EmployeeIssueSummaryDto>> GetByEmployeeAsync([FromQuery] GetEmployeeIssueListInput input) => _service.GetByEmployeeAsync(input);
}
