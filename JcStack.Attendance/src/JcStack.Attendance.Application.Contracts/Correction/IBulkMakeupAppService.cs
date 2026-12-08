using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

/// <summary>批量补卡：导出周期里缺卡的日子，HR 填好时间后预览、导入成补卡纠正。</summary>
public interface IBulkMakeupAppService : IApplicationService
{
    Task<BulkMakeupSummaryDto> GetSummaryAsync(string code);

    /// <summary>补卡表 xlsx，文件名 bulk-makeup-{周期}.xlsx。</summary>
    Task<IRemoteStreamContent> ExportAsync(string code, BulkMakeupExportInput input);

    Task<BulkMakeupPreviewDto> PreviewAsync(string code, BulkMakeupFileInput input);

    /// <summary>重新读文件、重新判一遍；有任何错误整份不导入。</summary>
    Task<BulkMakeupImportResultDto> ImportAsync(string code, BulkMakeupFileInput input);

    Task<BulkMakeupPreviewDto> PreviewEntriesAsync(string code, BulkMakeupEntriesInput input);

    /// <summary>重新判一遍；有任何错误全部不导入。</summary>
    Task<BulkMakeupImportResultDto> ImportEntriesAsync(string code, BulkMakeupEntriesInput input);
}
