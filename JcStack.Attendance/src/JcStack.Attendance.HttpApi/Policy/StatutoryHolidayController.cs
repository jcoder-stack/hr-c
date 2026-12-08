using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/statutory-holidays")]
public class StatutoryHolidayController : AttendanceController, IStatutoryHolidayAppService
{
    private readonly IStatutoryHolidayAppService _service;

    public StatutoryHolidayController(IStatutoryHolidayAppService service) => _service = service;

    [HttpGet("{year}")]
    public Task<StatutoryHolidayYearDto> GetAsync(int year) => _service.GetAsync(year);

    [HttpPost("{year}/refresh")]
    public Task<StatutoryHolidayYearDto> RefreshAsync(int year) => _service.RefreshAsync(year);
}
