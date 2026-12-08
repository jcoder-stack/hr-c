using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/shifts")]
public class ShiftController : AttendanceController, IShiftAppService
{
    private readonly IShiftAppService _service;

    public ShiftController(IShiftAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<ShiftDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<ShiftDto>> GetListAsync([FromQuery] GetShiftListInput input) => _service.GetListAsync(input);

    [HttpPost]
    public Task<ShiftDto> CreateAsync(CreateUpdateShiftDto input) => _service.CreateAsync(input);

    [HttpPut("{id}")]
    public Task<ShiftDto> UpdateAsync(Guid id, CreateUpdateShiftDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpPost("{id}/update/preview")]
    public Task<ConfigChangeImpactDto> GetUpdateImpactAsync(Guid id, CreateUpdateShiftDto input) => _service.GetUpdateImpactAsync(id, input);

    [HttpGet("{id}/version")]
    public Task<ShiftDto> GetVersionAsync(Guid id, [FromQuery] DateOnly? date) => _service.GetVersionAsync(id, date);

    [HttpDelete("{id}/version")]
    public Task<ListResultDto<SkippedPeriodDto>> DeleteVersionAsync(Guid id, [FromQuery] DateOnly? effectiveFrom, [FromQuery] bool undatedVersion = false) => _service.DeleteVersionAsync(id, effectiveFrom, undatedVersion);
}
