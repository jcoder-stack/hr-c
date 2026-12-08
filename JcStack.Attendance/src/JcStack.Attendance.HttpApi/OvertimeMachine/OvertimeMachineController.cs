using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;

namespace JcStack.Attendance.OvertimeMachine;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/overtime-machine")]
public class OvertimeMachineController : AttendanceController, IOvertimeMachineAppService
{
    private readonly IOvertimeMachineAppService _service;
    public OvertimeMachineController(IOvertimeMachineAppService service) => _service = service;

    [HttpGet]
    public Task<OvertimeMachineListDto> GetListAsync([FromQuery] GetOvertimeMachineListInput input) => _service.GetListAsync(input);

    [HttpGet("employees/{employeeId}")]
    public Task<OvertimeMachineEmployeeDto> GetEmployeeAsync(Guid employeeId, [FromQuery] DateOnly from, [FromQuery] DateOnly to) => _service.GetEmployeeAsync(employeeId, from, to);

    [HttpGet("issues")]
    public Task<OvertimeMachineIssueListDto> GetIssuesAsync([FromQuery] GetOvertimeMachineIssuesInput input) => _service.GetIssuesAsync(input);

    [HttpGet("export")]
    public Task<IRemoteStreamContent> ExportAsync([FromQuery] GetOvertimeMachineListInput input) => _service.ExportAsync(input);

    [HttpGet("persons/unassigned")]
    public Task<ListResultDto<OvertimeMachinePersonDto>> GetUnassignedAsync() => _service.GetUnassignedAsync();

    [HttpGet("persons")]
    public Task<ListResultDto<OvertimeMachinePersonDto>> GetPersonsAsync() => _service.GetPersonsAsync();

    [HttpPut("persons/{personId}")]
    public Task AssignAsync(Guid personId, AssignOvertimeMachinePersonDto input) => _service.AssignAsync(personId, input);

    [HttpGet("rules")]
    public Task<ListResultDto<OvertimeMachineRuleDto>> GetRulesAsync() => _service.GetRulesAsync();

    [HttpPost("rules")]
    public Task<OvertimeMachineRuleDto> SaveRuleAsync(SaveOvertimeMachineRuleDto input) => _service.SaveRuleAsync(input);

    [HttpDelete("rules/{id}")]
    public Task DeleteRuleAsync(Guid id) => _service.DeleteRuleAsync(id);

    [HttpGet("target")]
    public Task<OvertimeMachineTargetDto> GetTargetAsync() => _service.GetTargetAsync();

    [HttpGet("options")]
    public Task<OvertimeMachineOptionsDto> GetOptionsAsync() => _service.GetOptionsAsync();

    [HttpPut("target")]
    public Task SetTargetAsync(OvertimeMachineTargetDto input) => _service.SetTargetAsync(input);
}
