using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Schedule;

public interface IAssignmentRuleAppService : IApplicationService
{
    Task<AssignmentRuleDto> GetAsync(Guid id);
    Task<PagedResultDto<AssignmentRuleDto>> GetListAsync(GetAssignmentRuleListInput input);
    Task<AssignmentRuleDto> CreateAsync(CreateUpdateAssignmentRuleDto input);
    Task<AssignmentRuleDto> UpdateAsync(Guid id, CreateUpdateAssignmentRuleDto input);
    Task DeleteAsync(Guid id);
    Task<ExpansionOutcomeDto> ExpandAsync(Guid id);
    Task<ExpansionOutcomeDto> ExpandAllAsync();
    Task<ExpansionPlanDto> PreviewExpandAsync(Guid id);
    Task<ExpansionPlanDto> PreviewExpandAllAsync();
    Task<ExpansionPlanDto> PreviewSaveAsync(PreviewAssignmentRuleDto input);
    Task<ExpansionPlanDto> PreviewDeleteAsync(Guid id);
    /// <summary>把这条标签规则排到另一条之上，两条都重新对账。新的优先级数字由服务端算，调用方不自己编。</summary>
    Task<AssignmentRuleDto> PrioritiseAboveAsync(Guid id, PrioritiseRuleDto input);

    /// <summary>预览提升优先级会怎样，不落库：本规则与被让位的那条都要报，只看一边只是半个答案。</summary>
    Task<ExpansionPlanDto> PreviewPrioritiseAboveAsync(Guid id, PrioritiseRuleDto input);

    Task<AssignmentRuleDto> AddExclusionAsync(Guid id, RuleExclusionDto input);

    /// <summary>预览把这个人加入排除名单会怎样，不落库。排除只改本规则覆盖谁，不影响其它规则。</summary>
    Task<ExpansionPlanDto> PreviewAddExclusionAsync(Guid id, RuleExclusionDto input);

    Task<AssignmentRuleDto> RemoveExclusionAsync(Guid id, Guid employeeId);
    Task<RuleMembersDto> GetMembersAsync(Guid id);
}
