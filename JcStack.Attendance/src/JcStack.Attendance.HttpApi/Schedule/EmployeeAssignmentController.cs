using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/assignments")]
public class EmployeeAssignmentController : AttendanceController, IEmployeeAssignmentAppService
{
    private readonly IEmployeeAssignmentAppService _service;

    public EmployeeAssignmentController(IEmployeeAssignmentAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<EmployeeAssignmentDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<EmployeeAssignmentDto>> GetListAsync([FromQuery] GetEmployeeAssignmentListInput input) => _service.GetListAsync(input);

    [HttpPost]
    public Task<EmployeeAssignmentDto> CreateAsync(CreateEmployeeAssignmentDto input) => _service.CreateAsync(input);

    [HttpPost("batch")]
    public Task<ListResultDto<EmployeeAssignmentDto>> CreateBatchAsync(BatchCreateEmployeeAssignmentsDto input) => _service.CreateBatchAsync(input);

    [HttpPost("batch/preview")]
    public Task<BatchAssignmentPlanDto> PreviewBatchAsync(BatchCreateEmployeeAssignmentsDto input) => _service.PreviewBatchAsync(input);

    [HttpGet("scenarios")]
    public Task<ListResultDto<AssignmentScenarioItemDto>> GetScenarioListAsync([FromQuery] GetAssignmentScenarioListInput input) => _service.GetScenarioListAsync(input);

    [HttpPut("{id}")]
    public Task<EmployeeAssignmentDto> UpdateAsync(Guid id, UpdateEmployeeAssignmentDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);
}
