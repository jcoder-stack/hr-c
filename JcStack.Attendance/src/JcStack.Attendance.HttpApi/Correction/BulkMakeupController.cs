using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Area(AttendanceRemoteServiceConsts.ModuleName)]
[Route("api/attendance/periods")]
public class BulkMakeupController : AttendanceController, IBulkMakeupAppService
{
    private readonly IBulkMakeupAppService _service;
    public BulkMakeupController(IBulkMakeupAppService service) => _service = service;

    [HttpGet("{code}/bulk-makeup/summary")] public Task<BulkMakeupSummaryDto> GetSummaryAsync(string code) => _service.GetSummaryAsync(code);
    [HttpGet("{code}/bulk-makeup/export")] public Task<IRemoteStreamContent> ExportAsync(string code, [FromQuery] BulkMakeupExportInput input) => _service.ExportAsync(code, input);
    [HttpPost("{code}/bulk-makeup/preview")] public Task<BulkMakeupPreviewDto> PreviewAsync(string code, [FromForm] BulkMakeupFileInput input) => _service.PreviewAsync(code, input);
    [HttpPost("{code}/bulk-makeup/import")] public Task<BulkMakeupImportResultDto> ImportAsync(string code, [FromForm] BulkMakeupFileInput input) => _service.ImportAsync(code, input);
    [HttpPost("{code}/bulk-makeup/preview-entries")] public Task<BulkMakeupPreviewDto> PreviewEntriesAsync(string code, BulkMakeupEntriesInput input) => _service.PreviewEntriesAsync(code, input);
    [HttpPost("{code}/bulk-makeup/import-entries")] public Task<BulkMakeupImportResultDto> ImportEntriesAsync(string code, BulkMakeupEntriesInput input) => _service.ImportEntriesAsync(code, input);
}
