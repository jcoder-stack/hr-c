using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/holiday-calendars")]
public class HolidayCalendarController : AttendanceController, IHolidayCalendarAppService
{
    private readonly IHolidayCalendarAppService _service;

    public HolidayCalendarController(IHolidayCalendarAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<HolidayCalendarDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<HolidayCalendarDto>> GetListAsync([FromQuery] GetHolidayCalendarListInput input) => _service.GetListAsync(input);

    [HttpPost]
    public Task<HolidayCalendarDto> CreateAsync(CreateUpdateHolidayCalendarDto input) => _service.CreateAsync(input);

    [HttpPut("{id}")]
    public Task<HolidayCalendarDto> UpdateAsync(Guid id, CreateUpdateHolidayCalendarDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpPut("{id}/entries")]
    public Task<HolidayCalendarDto> ReplaceEntriesAsync(Guid id, ReplaceHolidayEntriesDto input) => _service.ReplaceEntriesAsync(id, input);

    [HttpPost("{id}/entries/preview")]
    public Task<ConfigChangeImpactDto> GetReplaceEntriesImpactAsync(Guid id, ReplaceHolidayEntriesDto input) => _service.GetReplaceEntriesImpactAsync(id, input);

    [HttpPost("{id}/set-default")]
    public Task<HolidayCalendarDto> SetDefaultAsync(Guid id) => _service.SetDefaultAsync(id);
}
