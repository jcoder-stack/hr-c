using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/attendance-days")]
public class AttendanceDayController : AttendanceController, IAttendanceDayAppService
{
    private readonly IAttendanceDayAppService _service;
    public AttendanceDayController(IAttendanceDayAppService service) => _service = service;

    [HttpGet("{id}")] public Task<AttendanceDayDto> GetAsync(Guid id) => _service.GetAsync(id);
    [HttpGet] public Task<ListResultDto<AttendanceDayDto>> GetListAsync([FromQuery] GetAttendanceDayListInput input) => _service.GetListAsync(input);
}
