using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class FrontlineWorkbenchController : AttendanceController, IFrontlineWorkbenchAppService
{
    private readonly IFrontlineWorkbenchAppService _service;
    public FrontlineWorkbenchController(IFrontlineWorkbenchAppService service) => _service = service;

    [HttpGet("{code}/frontline-workbench")]
    public Task<FrontlineWorkbenchDto> GetAsync(string code, [FromQuery] FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => _service.GetAsync(code, compareItems);

    [HttpGet("{code}/frontline-workbench/counts")]
    public Task<FrontlineWorkbenchCountsDto> GetCountsAsync(string code, [FromQuery] FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => _service.GetCountsAsync(code, compareItems);

    [HttpGet("{code}/frontline-workbench/export")]
    public Task<IRemoteStreamContent> ExportAsync(string code, [FromQuery] FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => _service.ExportAsync(code, compareItems);

    [HttpGet("{code}/frontline-workbench/leave-chase/export")]
    public Task<IRemoteStreamContent> ExportLeaveChaseAsync(string code, [FromQuery] FrontlineCompareItems compareItems = FrontlineCompareItems.Default)
        => _service.ExportLeaveChaseAsync(code, compareItems);
}
