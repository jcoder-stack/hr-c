using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/schedules")]
public class ScheduleController : AttendanceController, IScheduleAppService
{
    private readonly IScheduleAppService _service;

    public ScheduleController(IScheduleAppService service) => _service = service;

    [HttpPost("generate")]
    public Task<GenerateScheduleResultDto> GenerateAsync(GenerateScheduleInput input) => _service.GenerateAsync(input);

    [HttpGet]
    public Task<ListResultDto<EmployeeDayScheduleDto>> GetListAsync([FromQuery] GetScheduleListInput input) => _service.GetListAsync(input);

    [HttpGet("groups/{attendanceGroupId}")]
    public Task<ListResultDto<EmployeeDayScheduleDto>> GetGroupListAsync(GetGroupScheduleInput input) => _service.GetGroupListAsync(input);

    [HttpGet("roster")]
    public Task<RosterDto> GetRosterAsync([FromQuery] GetRosterInput input) => _service.GetRosterAsync(input);

    [HttpGet("resolve")]
    public Task<EmployeeDayScheduleDto?> ResolveAsync([FromQuery] Guid employeeId, [FromQuery] DateOnly date) => _service.ResolveAsync(employeeId, date);
}
