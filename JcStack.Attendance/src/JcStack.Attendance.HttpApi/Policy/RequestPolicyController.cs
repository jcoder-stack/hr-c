using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/request-policies")]
public class RequestPolicyController : AttendanceController, IRequestPolicyAppService
{
    private readonly IRequestPolicyAppService _service;
    public RequestPolicyController(IRequestPolicyAppService service) => _service = service;

    [HttpGet("{id}")] public Task<RequestPolicyDto> GetAsync(Guid id) => _service.GetAsync(id);
    [HttpGet] public Task<ListResultDto<RequestPolicyDto>> GetListAsync() => _service.GetListAsync();
    [HttpPost] public Task<RequestPolicyDto> CreateAsync(CreateUpdateRequestPolicyDto input) => _service.CreateAsync(input);
    [HttpPut("{id}")] public Task<RequestPolicyDto> UpdateAsync(Guid id, CreateUpdateRequestPolicyDto input) => _service.UpdateAsync(id, input);
    [HttpDelete("{id}")] public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);
}
