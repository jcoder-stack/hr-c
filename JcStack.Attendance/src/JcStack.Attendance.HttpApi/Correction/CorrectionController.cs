using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/corrections")]
public class CorrectionController : AttendanceController, ICorrectionAppService
{
    private readonly ICorrectionAppService _service;
    public CorrectionController(ICorrectionAppService service) => _service = service;

    [HttpGet("{id}")] public Task<CorrectionDto> GetAsync(Guid id) => _service.GetAsync(id);
    [HttpGet] public Task<PagedResultDto<CorrectionDto>> GetListAsync([FromQuery] GetCorrectionListInput input) => _service.GetListAsync(input);
    [HttpGet("by-employee/{employeeId}")] public Task<ListResultDto<CorrectionDto>> GetByEmployeeAsync(Guid employeeId, [FromQuery] DateOnly from, [FromQuery] DateOnly to) => _service.GetByEmployeeAsync(employeeId, from, to);
    [HttpPost("preview")] public Task<CorrectionPreviewDto> PreviewAsync(CreateCorrectionDto input) => _service.PreviewAsync(input);

    [HttpPost]
    [Consumes("multipart/form-data")]
    public Task<CorrectionDto> CreateAsync([FromForm] CreateCorrectionInput input) => _service.CreateAsync(input);

    [HttpPost("confirm/preview")] public Task<ConfirmPreviewDto> PreviewConfirmAsync(ConfirmDaysInput input) => _service.PreviewConfirmAsync(input);
    [HttpPost("confirm")] public Task<ConfirmResultDto> ConfirmAsync(ConfirmDaysInput input) => _service.ConfirmAsync(input);
    [HttpPost("confirm/revoke/preview")] public Task<RevokeConfirmPreviewDto> PreviewRevokeConfirmationsAsync(ConfirmDaysInput input) => _service.PreviewRevokeConfirmationsAsync(input);
    [HttpPost("confirm/revoke")] public Task<RevokeConfirmResultDto> RevokeConfirmationsAsync(ConfirmDaysInput input) => _service.RevokeConfirmationsAsync(input);

    [HttpPost("{id}/revoke/preview")] public Task<CorrectionPreviewDto> PreviewRevokeAsync(Guid id) => _service.PreviewRevokeAsync(id);
    [HttpPost("{id}/revoke")] public Task<CorrectionDto> RevokeAsync(Guid id, RevokeCorrectionInput input) => _service.RevokeAsync(id, input);
    [HttpGet("{id}/attachments/{attachmentId}")] public Task<IRemoteStreamContent> DownloadAttachmentAsync(Guid id, Guid attachmentId) => _service.DownloadAttachmentAsync(id, attachmentId);
    [HttpGet("export/{periodCode}")] public Task<IRemoteStreamContent> ExportAsync(string periodCode) => _service.ExportAsync(periodCode);
}
