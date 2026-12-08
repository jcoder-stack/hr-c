using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class IssueTrendController : AttendanceController, IIssueTrendAppService
{
    private readonly IIssueTrendAppService _service;
    public IssueTrendController(IIssueTrendAppService service) => _service = service;

    [HttpGet("{code}/issue-trend")]
    public Task<IssueTrendDto> GetAsync(string code) => _service.GetAsync(code);
}
