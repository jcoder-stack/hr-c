using System;
using System.Threading.Tasks;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;

namespace JcStack.Attendance.Schedule;

[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Area(AttendanceRemoteServiceConsts.ModuleName)]
[Route("api/attendance/periods")]
public class ScheduleAnomalyController : AttendanceController, IScheduleAnomalyAppService
{
    private readonly IScheduleAnomalyAppService _service;
    public ScheduleAnomalyController(IScheduleAnomalyAppService service) => _service = service;

    [HttpGet("{code}/schedule-anomalies/summary")] public Task<ScheduleAnomalySummaryDto> GetSummaryAsync(string code) => _service.GetSummaryAsync(code);
    [HttpGet("{code}/schedule-anomalies/people")] public Task<PagedResultDto<ScheduleAnomalyPersonDto>> GetPeopleAsync(string code, [FromQuery] GetScheduleAnomalyPeopleInput input) => _service.GetPeopleAsync(code, input);
    [HttpGet("{code}/schedule-anomalies/export")] public Task<IRemoteStreamContent> ExportAsync(string code) => _service.ExportAsync(code);
    [HttpGet("{code}/schedule-anomalies/off-schedule-dates")] public Task<ListResultDto<OffScheduleDateDto>> GetOffScheduleDatesAsync(string code) => _service.GetOffScheduleDatesAsync(code);
    [HttpGet("{code}/schedule-anomalies/off-schedule-day")] public Task<PagedResultDto<OffScheduleDayRowDto>> GetOffScheduleDayAsync(string code, [FromQuery] GetOffScheduleDayInput input) => _service.GetOffScheduleDayAsync(code, input);
    [HttpPost("{code}/schedule-anomalies/off-schedule-reviews")] public Task<int> MarkOffScheduleReviewedAsync(string code, [FromBody] MarkOffScheduleReviewedInput input) => _service.MarkOffScheduleReviewedAsync(code, input);
    [HttpDelete("{code}/schedule-anomalies/off-schedule-reviews")]
    public Task RevokeOffScheduleReviewAsync(string code, [FromQuery] Guid employeeId, [FromQuery] DateOnly date) => _service.RevokeOffScheduleReviewAsync(code, employeeId, date);
}
