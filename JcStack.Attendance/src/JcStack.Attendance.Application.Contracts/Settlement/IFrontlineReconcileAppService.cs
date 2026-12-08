using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

public interface IFrontlineReconcileAppService : IApplicationService
{
    /// <summary>拿这个周期在用的文员表（从数据源导入，每个文件名最近一次没回滚的那份）与系统当前的数字现比；没导入过时 Files 为空。</summary>
    Task<FrontlineReconcileResultDto> GetAsync(string code, FrontlineCompareItems items = FrontlineCompareItems.Default);
    /// <summary>与 <see cref="GetAsync"/> 同一次比对，只回有差异人数与待处理天数。</summary>
    Task<FrontlineReconcileCountsDto> GetCountsAsync(string code, FrontlineCompareItems items = FrontlineCompareItems.Default);
    /// <summary>对一批天的差异选以文员表或以系统为准；同一天再选会撤掉之前的选择。整批一起成功或一起失败。</summary>
    Task DecideAsync(string code, FrontlineDecisionBatchInput input);
    /// <summary>解除一天的选择，回到系统原算法。</summary>
    Task RevokeAsync(string code, FrontlineRevokeInput input);
}
