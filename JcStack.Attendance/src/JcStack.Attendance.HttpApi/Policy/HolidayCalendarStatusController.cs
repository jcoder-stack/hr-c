using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/holiday-calendars")]
public class HolidayCalendarStatusController : AttendanceController, IHolidayCalendarStatusAppService
{
    private readonly IHolidayCalendarStatusAppService _service;

    public HolidayCalendarStatusController(IHolidayCalendarStatusAppService service) => _service = service;

    [HttpGet("next-year-status")]
    public Task<NextYearCalendarStatusDto> GetNextYearStatusAsync() => _service.GetNextYearStatusAsync();
}
