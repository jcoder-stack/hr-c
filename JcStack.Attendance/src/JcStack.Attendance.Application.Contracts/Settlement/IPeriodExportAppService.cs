using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

public interface IPeriodExportAppService : IApplicationService
{
    /// <summary>input.Format 取 xlsx / csv 以外的值抛 AbpValidationException。</summary>
    Task<IRemoteStreamContent> ExportAsync(string code, GetPeriodExportInput input);
    /// <summary>按与异常清单相同的筛选导出 xlsx：概况、按类型、逐日明细、说明四张表。</summary>
    Task<IRemoteStreamContent> ExportIssuesAsync(string code, GetIssueExportInput input);
    Task<IRemoteStreamContent> ExportSetupIssuesAsync(string code);
}
