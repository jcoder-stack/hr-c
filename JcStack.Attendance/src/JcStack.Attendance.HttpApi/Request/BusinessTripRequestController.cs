using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/business-trip-requests")]
public class BusinessTripRequestController : AttendanceController, IBusinessTripRequestAppService
{
    private readonly IBusinessTripRequestAppService _service;
    public BusinessTripRequestController(IBusinessTripRequestAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<BusinessTripRequestDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<BusinessTripRequestDto>> GetListAsync([FromQuery] GetRequestListInput input) => _service.GetListAsync(input);
}
