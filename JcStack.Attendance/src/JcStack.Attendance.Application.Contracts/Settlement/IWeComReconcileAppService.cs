using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

public interface IWeComReconcileAppService : IApplicationService
{
    /// <summary>上传企微月报，与周期汇总逐人逐列比对；读出的内容按周期保存（覆盖上一次），原文件不存。</summary>
    Task<WeComReconcileResultDto> ReconcileAsync(string code, WeComReconcileInput input);
    /// <summary>拿这个周期最近一次上传的月报内容与系统当前的数字现比；没上传过时 SavedAtUtc 为空。</summary>
    Task<WeComReconcileResultDto> GetAsync(string code);
}
