using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class OvertimeReviewController : AttendanceController, IOvertimeReviewAppService
{
    private readonly IOvertimeReviewAppService _service;
    public OvertimeReviewController(IOvertimeReviewAppService service) => _service = service;

    [HttpGet("{code}/overtime-reviews")] public Task<OvertimeReviewListResultDto> GetListAsync(string code, [FromQuery] GetOvertimeReviewsInput input) => _service.GetListAsync(code, input);
    [HttpPost("{code}/overtime-reviews/resolve")] public Task<OvertimeReviewBatchResultDto> ResolveAsync(string code, ResolveOvertimeReviewsInput input) => _service.ResolveAsync(code, input);
    [HttpPost("{code}/overtime-reviews/resolve-filtered")] public Task<OvertimeReviewBatchResultDto> ResolveFilteredAsync(string code, ResolveFilteredOvertimeReviewsInput input) => _service.ResolveFilteredAsync(code, input);
    [HttpGet("{code}/overtime-reviews/export")] public Task<IRemoteStreamContent> ExportAsync(string code, [FromQuery] ExportOvertimeReviewsInput input) => _service.ExportAsync(code, input);
    [HttpPost("{code}/overtime-reviews/revoke")] public Task RevokeAsync(string code, RevokeOvertimeReviewsInput input) => _service.RevokeAsync(code, input);
}
