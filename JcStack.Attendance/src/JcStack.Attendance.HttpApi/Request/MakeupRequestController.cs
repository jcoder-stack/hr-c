using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/makeup-requests")]
public class MakeupRequestController : AttendanceController, IMakeupRequestAppService
{
    private readonly IMakeupRequestAppService _service;
    public MakeupRequestController(IMakeupRequestAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<MakeupRequestDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<MakeupRequestDto>> GetListAsync([FromQuery] GetRequestListInput input) => _service.GetListAsync(input);
}
