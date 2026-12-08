using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Settings;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/settings")]
public class AttendanceSettingsController : AttendanceController, IAttendanceSettingsAppService
{
    private readonly IAttendanceSettingsAppService _service;

    public AttendanceSettingsController(IAttendanceSettingsAppService service) => _service = service;

    [HttpGet]
    public Task<AttendanceSettingsDto> GetAsync() => _service.GetAsync();

    [HttpPut]
    public Task UpdateAsync(AttendanceSettingsDto input) => _service.UpdateAsync(input);
}
