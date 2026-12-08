using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class FrontlineReconcileController : AttendanceController, IFrontlineReconcileAppService
{
    private readonly IFrontlineReconcileAppService _service;
    public FrontlineReconcileController(IFrontlineReconcileAppService service) => _service = service;

    [HttpGet("{code}/frontline-reconcile")]
    public Task<FrontlineReconcileResultDto> GetAsync(string code, [FromQuery] FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => _service.GetAsync(code, compareItems);

    [HttpGet("{code}/frontline-reconcile/counts")]
    public Task<FrontlineReconcileCountsDto> GetCountsAsync(string code, [FromQuery] FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => _service.GetCountsAsync(code, compareItems);

    [HttpPost("{code}/frontline-reconcile/decisions")]
    public Task DecideAsync(string code, FrontlineDecisionBatchInput input) => _service.DecideAsync(code, input);

    [HttpPost("{code}/frontline-reconcile/decisions/revoke")]
    public Task RevokeAsync(string code, FrontlineRevokeInput input) => _service.RevokeAsync(code, input);
}
