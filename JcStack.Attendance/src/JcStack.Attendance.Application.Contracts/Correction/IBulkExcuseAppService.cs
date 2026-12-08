using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

/// <summary>批量豁免旷工：导出周期里旷工的日子，HR 在 Excel 里核对、填确认与备注后预览、导入成豁免判定纠正。</summary>
public interface IBulkExcuseAppService : IApplicationService
{
    Task<BulkExcuseSummaryDto> GetSummaryAsync(string code);

    /// <summary>豁免表 xlsx，文件名 bulk-excuse-{周期}.xlsx。</summary>
    Task<IRemoteStreamContent> ExportAsync(string code, BulkExcuseExportInput input);

    Task<BulkExcusePreviewDto> PreviewAsync(string code, BulkExcuseFileInput input);

    /// <summary>重新读文件、重新判一遍；有任何错误整份不导入。</summary>
    Task<BulkExcuseImportResultDto> ImportAsync(string code, BulkExcuseFileInput input);
}
