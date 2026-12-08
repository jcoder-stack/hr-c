using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/outing-requests")]
public class OutingRequestController : AttendanceController, IOutingRequestAppService
{
    private readonly IOutingRequestAppService _service;
    public OutingRequestController(IOutingRequestAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<OutingRequestDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<OutingRequestDto>> GetListAsync([FromQuery] GetRequestListInput input) => _service.GetListAsync(input);
}
