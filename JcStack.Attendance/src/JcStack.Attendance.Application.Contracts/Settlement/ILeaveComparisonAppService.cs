using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>假勤对比确认：按时刻请的假企微统计时长与系统核算不一致时，HR 选以哪边为准。选择记成纠正，留痕可撤回，提交后重算涉及的天。</summary>
public interface ILeaveComparisonAppService : IApplicationService
{
    Task<LeaveComparisonListResultDto> GetListAsync(string code, GetLeaveComparisonsInput input);
    Task DecideAsync(string code, Guid leaveRequestId, DecideLeaveComparisonInput input);
    Task RevokeAsync(string code, Guid leaveRequestId);
}
