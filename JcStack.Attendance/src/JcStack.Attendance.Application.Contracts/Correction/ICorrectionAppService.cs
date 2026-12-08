using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

public interface ICorrectionAppService : IApplicationService
{
    Task<CorrectionDto> GetAsync(Guid id);
    Task<PagedResultDto<CorrectionDto>> GetListAsync(GetCorrectionListInput input);
    Task<ListResultDto<CorrectionDto>> GetByEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to);
    Task<CorrectionPreviewDto> PreviewAsync(CreateCorrectionDto input);
    Task<CorrectionDto> CreateAsync(CreateCorrectionInput input);
    Task<ConfirmPreviewDto> PreviewConfirmAsync(ConfirmDaysInput input);
    Task<ConfirmResultDto> ConfirmAsync(ConfirmDaysInput input);
    Task<RevokeConfirmPreviewDto> PreviewRevokeConfirmationsAsync(ConfirmDaysInput input);
    Task<RevokeConfirmResultDto> RevokeConfirmationsAsync(ConfirmDaysInput input);
    Task<CorrectionPreviewDto> PreviewRevokeAsync(Guid id);
    Task<CorrectionDto> RevokeAsync(Guid id, RevokeCorrectionInput input);
    Task<IRemoteStreamContent> DownloadAttachmentAsync(Guid id, Guid attachmentId);
    Task<IRemoteStreamContent> ExportAsync(string periodCode);
}
