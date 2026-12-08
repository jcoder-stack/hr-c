using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/schedule-overrides")]
public class ScheduleOverrideController : AttendanceController, IScheduleOverrideAppService
{
    private readonly IScheduleOverrideAppService _service;

    public ScheduleOverrideController(IScheduleOverrideAppService service) => _service = service;

    [HttpGet]
    public Task<PagedResultDto<ScheduleOverrideDto>> GetListAsync([FromQuery] GetScheduleOverrideListInput input) => _service.GetListAsync(input);

    [HttpPost("batch")]
    public Task<ListResultDto<ScheduleOverrideDto>> CreateBatchAsync(BatchScheduleOverrideDto input) => _service.CreateBatchAsync(input);

    [HttpPost("batch/preview")]
    public Task<ScheduleOverridePlanDto> PreviewBatchAsync(BatchScheduleOverrideDto input) => _service.PreviewBatchAsync(input);

    [HttpPost("swap")]
    public Task<ListResultDto<ScheduleOverrideDto>> SwapAsync(SwapScheduleDaysDto input) => _service.SwapAsync(input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpDelete]
    public Task DeleteRangeAsync([FromQuery] ScheduleOverrideScope scope, [FromQuery] Guid targetId, [FromQuery] DateOnly from, [FromQuery] DateOnly to)
        => _service.DeleteRangeAsync(scope, targetId, from, to);
}
