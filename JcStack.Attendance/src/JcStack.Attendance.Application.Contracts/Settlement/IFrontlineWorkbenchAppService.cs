using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

/// <summary>一线工作台：加班核对与一线人员对账合在一处看。</summary>
public interface IFrontlineWorkbenchAppService : IApplicationService
{
    Task<FrontlineWorkbenchDto> GetAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default);
    Task<FrontlineWorkbenchCountsDto> GetCountsAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default);
    /// <summary>综合标签一人一行的 xlsx。</summary>
    Task<IRemoteStreamContent> ExportAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default);
    /// <summary>催补假单名单：文员写了请假、系统这天没有假单的天。</summary>
    Task<IRemoteStreamContent> ExportLeaveChaseAsync(string code, FrontlineCompareItems compareItems = FrontlineCompareItems.Default);
}
