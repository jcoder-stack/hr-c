using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class PeriodExportController : AttendanceController, IPeriodExportAppService
{
    private readonly IPeriodExportAppService _service;
    public PeriodExportController(IPeriodExportAppService service) => _service = service;

    [HttpGet("{code}/export")] public Task<IRemoteStreamContent> ExportAsync(string code, [FromQuery] GetPeriodExportInput input) => _service.ExportAsync(code, input);
    [HttpGet("{code}/issues/export")] public Task<IRemoteStreamContent> ExportIssuesAsync(string code, [FromQuery] GetIssueExportInput input) => _service.ExportIssuesAsync(code, input);
    [HttpGet("{code}/setup-issues/export")] public Task<IRemoteStreamContent> ExportSetupIssuesAsync(string code) => _service.ExportSetupIssuesAsync(code);
}
