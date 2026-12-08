using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Area(AttendanceRemoteServiceConsts.ModuleName)]
[Route("api/attendance/periods")]
public class WeComNoRecordController : AttendanceController, IWeComNoRecordAppService
{
    private readonly IWeComNoRecordAppService _service;
    public WeComNoRecordController(IWeComNoRecordAppService service) => _service = service;

    [HttpGet("{code}/wecom-no-records/summary")] public Task<WeComNoRecordSummaryDto> GetSummaryAsync(string code) => _service.GetSummaryAsync(code);
    [HttpGet("{code}/wecom-no-records")] public Task<ListResultDto<WeComNoRecordGroupDto>> GetListAsync(string code, [FromQuery] WeComNoRecordState state = WeComNoRecordState.Pending) => _service.GetListAsync(code, state);
}
