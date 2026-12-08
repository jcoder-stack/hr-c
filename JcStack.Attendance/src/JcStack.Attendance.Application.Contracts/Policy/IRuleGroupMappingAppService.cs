using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Policy;

/// <summary>HR 维护企微规则名与花名册组名到考勤组的对应；保存后受影响员工的企微规则分配随之重新生成并重算。</summary>
public interface IRuleGroupMappingAppService : IApplicationService
{
    /// <summary>全部登记，按名称、生效日排序；对应表只有几十行，不分页。</summary>
    Task<ListResultDto<RuleGroupMappingDto>> GetListAsync();
    Task<RuleGroupMappingDto> CreateAsync(CreateRuleGroupMappingDto input);
    Task<RuleGroupMappingDto> UpdateAsync(Guid id, UpdateRuleGroupMappingDto input);
    /// <summary>返回删除后重新生成分配时没能自动排上重算的周期。</summary>
    Task<ListResultDto<SkippedPeriodDto>> DeleteAsync(Guid id);
    /// <summary>[from, to] 里按对应表解析为未登记的规则名；已封账的日子不算，那几天登记了也不再改。</summary>
    Task<ListResultDto<UnregisteredRuleNameDto>> GetUnregisteredAsync(DateOnly from, DateOnly to);
    /// <summary>按当前对应表重建全部有规则段的员工（含离职）的企微规则分配，封账日子不动；再次调用没有变化时不写不重算。
    /// 返回没能自动排上重算的周期。</summary>
    Task<ListResultDto<SkippedPeriodDto>> RegenerateAllAsync();
    Task<RuleMappingSettingsDto> GetSettingsAsync();
    /// <summary>保存设置；企微规则分配起始日变了就按 <see cref="RegenerateAllAsync"/> 重建全员。返回没能自动排上重算的周期。</summary>
    Task<ListResultDto<SkippedPeriodDto>> UpdateSettingsAsync(RuleMappingSettingsDto input);
}
