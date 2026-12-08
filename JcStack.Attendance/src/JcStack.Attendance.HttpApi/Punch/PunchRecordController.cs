using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;

namespace JcStack.Attendance.Punch;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/punches")]
public class PunchRecordController : AttendanceController, IPunchRecordAppService
{
    private readonly IPunchRecordAppService _service;
    public PunchRecordController(IPunchRecordAppService service) => _service = service;

    [HttpGet]
    public Task<PagedResultDto<PunchRecordDto>> GetListAsync([FromQuery] GetPunchListInput input) => _service.GetListAsync(input);

    [HttpGet("unscheduled")]
    public Task<ListResultDto<UnscheduledPunchDayDto>> GetUnscheduledListAsync([FromQuery] GetUnscheduledPunchesInput input) => _service.GetUnscheduledListAsync(input);
}
