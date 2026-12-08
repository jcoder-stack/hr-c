using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/assignment-rules")]
public class AssignmentRuleController : AttendanceController, IAssignmentRuleAppService
{
    private readonly IAssignmentRuleAppService _service;

    public AssignmentRuleController(IAssignmentRuleAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<AssignmentRuleDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<AssignmentRuleDto>> GetListAsync([FromQuery] GetAssignmentRuleListInput input) => _service.GetListAsync(input);

    [HttpPost]
    public Task<AssignmentRuleDto> CreateAsync(CreateUpdateAssignmentRuleDto input) => _service.CreateAsync(input);

    [HttpPut("{id}")]
    public Task<AssignmentRuleDto> UpdateAsync(Guid id, CreateUpdateAssignmentRuleDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpPost("{id}/expand")]
    public Task<ExpansionOutcomeDto> ExpandAsync(Guid id) => _service.ExpandAsync(id);

    [HttpPost("expand")]
    public Task<ExpansionOutcomeDto> ExpandAllAsync() => _service.ExpandAllAsync();

    [HttpPost("{id}/expand/preview")]
    public Task<ExpansionPlanDto> PreviewExpandAsync(Guid id) => _service.PreviewExpandAsync(id);

    [HttpPost("expand/preview")]
    public Task<ExpansionPlanDto> PreviewExpandAllAsync() => _service.PreviewExpandAllAsync();

    [HttpPost("preview")]
    public Task<ExpansionPlanDto> PreviewSaveAsync(PreviewAssignmentRuleDto input) => _service.PreviewSaveAsync(input);

    [HttpPost("{id}/delete/preview")]
    public Task<ExpansionPlanDto> PreviewDeleteAsync(Guid id) => _service.PreviewDeleteAsync(id);

    [HttpPost("{id}/prioritise")]
    public Task<AssignmentRuleDto> PrioritiseAboveAsync(Guid id, PrioritiseRuleDto input) => _service.PrioritiseAboveAsync(id, input);

    [HttpPost("{id}/prioritise/preview")]
    public Task<ExpansionPlanDto> PreviewPrioritiseAboveAsync(Guid id, PrioritiseRuleDto input) => _service.PreviewPrioritiseAboveAsync(id, input);

    [HttpPost("{id}/exclusions")]
    public Task<AssignmentRuleDto> AddExclusionAsync(Guid id, RuleExclusionDto input) => _service.AddExclusionAsync(id, input);

    [HttpPost("{id}/exclusions/preview")]
    public Task<ExpansionPlanDto> PreviewAddExclusionAsync(Guid id, RuleExclusionDto input) => _service.PreviewAddExclusionAsync(id, input);

    [HttpDelete("{id}/exclusions/{employeeId}")]
    public Task<AssignmentRuleDto> RemoveExclusionAsync(Guid id, Guid employeeId) => _service.RemoveExclusionAsync(id, employeeId);

    [HttpGet("{id}/members")]
    public Task<RuleMembersDto> GetMembersAsync(Guid id) => _service.GetMembersAsync(id);
}
