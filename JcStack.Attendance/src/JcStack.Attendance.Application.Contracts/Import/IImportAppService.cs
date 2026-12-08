using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Import;

public interface IImportAppService : IApplicationService
{
    Task<ImportBatchDto> ImportAsync(ImportFileInput input);
    Task<ImportBatchDto> GetAsync(Guid id);
    Task<PagedResultDto<ImportBatchDto>> GetListAsync(GetImportBatchListInput input);
    Task<ImportBatchDto> RollbackAsync(Guid id);
    /// <summary>下载我们自己定的空模板（仅排班表）。</summary>
    Task<IRemoteStreamContent> GetTemplateAsync(ImportKind kind);
    /// <summary>可上传的各种类认文件的依据（sheet 与必需列）、有没有模板，导入对话框据此写说明。</summary>
    Task<ImportFormatsDto> GetFormatsAsync();
}
