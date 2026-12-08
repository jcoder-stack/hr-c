using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/employees")]
public class EmployeeController : AttendanceController, IEmployeeAppService
{
    private readonly IEmployeeAppService _service;

    public EmployeeController(IEmployeeAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<EmployeeDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<EmployeeDto>> GetListAsync([FromQuery] GetEmployeeListInput input) => _service.GetListAsync(input);

    [HttpPut("{id}")]
    public Task<EmployeeDto> UpdateAsync(Guid id, UpdateEmployeeDto input) => _service.UpdateAsync(id, input);

    [HttpPut("{id}/pay-type")]
    public Task<EmployeeDto> SetPayTypeAsync(Guid id, SetEmployeePayTypeDto input) => _service.SetPayTypeAsync(id, input);

    [HttpGet("{id}/termination/preview")]
    public Task<TerminationPreviewDto> PreviewTerminationAsync(Guid id, [FromQuery] DateOnly leaveDate) => _service.PreviewTerminationAsync(id, leaveDate);

    [HttpPost("{id}/termination")]
    public Task<EmployeeDto> TerminateAsync(Guid id, TerminateEmployeeDto input) => _service.TerminateAsync(id, input);

    [HttpPost("{id}/rehire")]
    public Task<EmployeeDto> RehireAsync(Guid id, RehireEmployeeDto input) => _service.RehireAsync(id, input);
}
