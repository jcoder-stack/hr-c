using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/leave-requests")]
public class LeaveRequestController : AttendanceController, ILeaveRequestAppService
{
    private readonly ILeaveRequestAppService _service;
    public LeaveRequestController(ILeaveRequestAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<LeaveRequestDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<LeaveRequestDto>> GetListAsync([FromQuery] GetRequestListInput input) => _service.GetListAsync(input);
}
