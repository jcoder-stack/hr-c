using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Correction;

[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Area(AttendanceRemoteServiceConsts.ModuleName)]
[Route("api/attendance/periods")]
public class BulkExcuseController : AttendanceController, IBulkExcuseAppService
{
    private readonly IBulkExcuseAppService _service;
    public BulkExcuseController(IBulkExcuseAppService service) => _service = service;

    [HttpGet("{code}/bulk-excuse/summary")] public Task<BulkExcuseSummaryDto> GetSummaryAsync(string code) => _service.GetSummaryAsync(code);
    [HttpGet("{code}/bulk-excuse/export")] public Task<IRemoteStreamContent> ExportAsync(string code, [FromQuery] BulkExcuseExportInput input) => _service.ExportAsync(code, input);
    [HttpPost("{code}/bulk-excuse/preview")] public Task<BulkExcusePreviewDto> PreviewAsync(string code, [FromForm] BulkExcuseFileInput input) => _service.PreviewAsync(code, input);
    [HttpPost("{code}/bulk-excuse/import")] public Task<BulkExcuseImportResultDto> ImportAsync(string code, [FromForm] BulkExcuseFileInput input) => _service.ImportAsync(code, input);
}
