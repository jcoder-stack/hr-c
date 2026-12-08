using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class AdjustedRequestController : AttendanceController, IAdjustedRequestAppService
{
    private readonly IAdjustedRequestAppService _service;
    public AdjustedRequestController(IAdjustedRequestAppService service) => _service = service;

    [HttpGet("{code}/adjusted-requests")] public Task<AdjustedRequestListResultDto> GetListAsync(string code, [FromQuery] GetAdjustedRequestsInput input) => _service.GetListAsync(code, input);
}
