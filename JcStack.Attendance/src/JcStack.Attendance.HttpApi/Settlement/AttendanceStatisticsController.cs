using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/statistics")]
public class AttendanceStatisticsController : AttendanceController, IAttendanceStatisticsAppService
{
    private readonly IAttendanceStatisticsAppService _service;
    public AttendanceStatisticsController(IAttendanceStatisticsAppService service) => _service = service;

    [HttpGet]
    public Task<AttendanceStatisticsDto> GetAsync([FromQuery] GetAttendanceStatisticsInput input) => _service.GetAsync(input);

    [HttpGet("export")]
    public Task<IRemoteStreamContent> ExportAsync([FromQuery] GetAttendanceStatisticsInput input) => _service.ExportAsync(input);
}
