using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.OvertimeMachine;

public interface IOvertimeMachineAppService : IApplicationService
{
    /// <summary>按人一行的弹性时长统计；待对应的人不在内。</summary>
    Task<OvertimeMachineListDto> GetListAsync(GetOvertimeMachineListInput input);
    Task<OvertimeMachineEmployeeDto> GetEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to);
    /// <summary>有异常的人天，一人一天一行。</summary>
    Task<OvertimeMachineIssueListDto> GetIssuesAsync(GetOvertimeMachineIssuesInput input);
    /// <summary>导出当前筛选的全体，不分页。</summary>
    Task<IRemoteStreamContent> ExportAsync(GetOvertimeMachineListInput input);

    /// <summary>有卡但还没对应员工的人。</summary>
    Task<ListResultDto<OvertimeMachinePersonDto>> GetUnassignedAsync();
    Task<ListResultDto<OvertimeMachinePersonDto>> GetPersonsAsync();
    /// <summary>对应到员工；员工为空即清除。对该人全部卡生效。</summary>
    Task AssignAsync(Guid personId, AssignOvertimeMachinePersonDto input);

    Task<ListResultDto<OvertimeMachineRuleDto>> GetRulesAsync();
    /// <summary>同一考勤组同一生效日已有规则时覆盖。</summary>
    Task<OvertimeMachineRuleDto> SaveRuleAsync(SaveOvertimeMachineRuleDto input);
    Task DeleteRuleAsync(Guid id);

    /// <summary>租户的每月目标时长，只用于导出。</summary>
    Task<OvertimeMachineTargetDto> GetTargetAsync();
    Task SetTargetAsync(OvertimeMachineTargetDto input);

    /// <summary>筛选下拉用的部门与考勤组，只有编号与名称。</summary>
    Task<OvertimeMachineOptionsDto> GetOptionsAsync();
}
