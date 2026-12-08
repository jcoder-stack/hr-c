using System.Threading.Tasks;
using Volo.Abp.Content;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>加班核对：周期内每人每天的加班申请与系统加班对照，由 HR 逐条或批量确认计入月报的加班。</summary>
public interface IOvertimeReviewAppService : IApplicationService
{
    Task<OvertimeReviewListResultDto> GetListAsync(string code, GetOvertimeReviewsInput input);
    Task<OvertimeReviewBatchResultDto> ResolveAsync(string code, ResolveOvertimeReviewsInput input);
    Task<OvertimeReviewBatchResultDto> ResolveFilteredAsync(string code, ResolveFilteredOvertimeReviewsInput input);
    Task RevokeAsync(string code, RevokeOvertimeReviewsInput input);
    /// <summary>按列表的筛选导出 xlsx，不分页。</summary>
    Task<IRemoteStreamContent> ExportAsync(string code, ExportOvertimeReviewsInput input);
}
