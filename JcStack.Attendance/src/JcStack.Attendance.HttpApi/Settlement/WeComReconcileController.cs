using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class WeComReconcileController : AttendanceController, IWeComReconcileAppService
{
    private readonly IWeComReconcileAppService _service;
    public WeComReconcileController(IWeComReconcileAppService service) => _service = service;

    [HttpGet("{code}/wecom-reconcile")]
    public Task<WeComReconcileResultDto> GetAsync(string code) => _service.GetAsync(code);

    [HttpPost("{code}/wecom-reconcile")]
    [Consumes("multipart/form-data")]
    public Task<WeComReconcileResultDto> ReconcileAsync(string code, [FromForm] WeComReconcileInput input) => _service.ReconcileAsync(code, input);
}
