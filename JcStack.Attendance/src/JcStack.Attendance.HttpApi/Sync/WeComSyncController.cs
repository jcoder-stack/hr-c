using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Sync;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/wecom-sync")]
public class WeComSyncController : AttendanceController, IWeComSyncAppService
{
    private readonly IWeComSyncAppService _service;

    public WeComSyncController(IWeComSyncAppService service) => _service = service;

    [HttpGet("settings")]
    public Task<WeComSyncSettingsDto> GetSettingsAsync() => _service.GetSettingsAsync();

    [HttpPut("settings")]
    public Task UpdateSettingsAsync(UpdateWeComSyncSettingsInput input) => _service.UpdateSettingsAsync(input);

    [HttpPost("test-connection")]
    public Task<WeComConnectionTestResultDto> TestConnectionAsync() => _service.TestConnectionAsync();

    [HttpGet("status")]
    public Task<WeComSyncStatusDto> GetStatusAsync() => _service.GetStatusAsync();

    [HttpGet("approval-controls")]
    public Task<WeComApprovalControlsDto> GetApprovalControlsAsync() => _service.GetApprovalControlsAsync();
}
