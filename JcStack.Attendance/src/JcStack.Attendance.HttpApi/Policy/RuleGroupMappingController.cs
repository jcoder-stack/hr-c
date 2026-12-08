using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/rule-mappings")]
public class RuleGroupMappingController : AttendanceController, IRuleGroupMappingAppService
{
    private readonly IRuleGroupMappingAppService _service;

    public RuleGroupMappingController(IRuleGroupMappingAppService service) => _service = service;

    [HttpGet]
    public Task<ListResultDto<RuleGroupMappingDto>> GetListAsync() => _service.GetListAsync();

    [HttpPost]
    public Task<RuleGroupMappingDto> CreateAsync(CreateRuleGroupMappingDto input) => _service.CreateAsync(input);

    [HttpPut("{id}")]
    public Task<RuleGroupMappingDto> UpdateAsync(Guid id, UpdateRuleGroupMappingDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task<ListResultDto<SkippedPeriodDto>> DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpPost("regenerate-all")]
    public Task<ListResultDto<SkippedPeriodDto>> RegenerateAllAsync() => _service.RegenerateAllAsync();

    [HttpGet("settings")]
    public Task<RuleMappingSettingsDto> GetSettingsAsync() => _service.GetSettingsAsync();

    [HttpPut("settings")]
    public Task<ListResultDto<SkippedPeriodDto>> UpdateSettingsAsync(RuleMappingSettingsDto input) => _service.UpdateSettingsAsync(input);

    [HttpGet("unregistered")]
    public Task<ListResultDto<UnregisteredRuleNameDto>> GetUnregisteredAsync([FromQuery] DateOnly from, [FromQuery] DateOnly to) => _service.GetUnregisteredAsync(from, to);
}
