using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/attendance-groups")]
public class AttendanceGroupController : AttendanceController, IAttendanceGroupAppService
{
    private readonly IAttendanceGroupAppService _service;

    public AttendanceGroupController(IAttendanceGroupAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<AttendanceGroupDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<AttendanceGroupDto>> GetListAsync([FromQuery] GetAttendanceGroupListInput input) => _service.GetListAsync(input);

    [HttpPost]
    public Task<AttendanceGroupDto> CreateAsync(CreateUpdateAttendanceGroupDto input) => _service.CreateAsync(input);

    [HttpPut("{id}")]
    public Task<AttendanceGroupDto> UpdateAsync(Guid id, CreateUpdateAttendanceGroupDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpPost("{id}/activate")]
    public Task<AttendanceGroupDto> ActivateAsync(Guid id) => _service.ActivateAsync(id);

    [HttpPost("{id}/deactivate")]
    public Task<AttendanceGroupDto> DeactivateAsync(Guid id) => _service.DeactivateAsync(id);

    [HttpPost("{id}/update/preview")]
    public Task<ConfigChangeImpactDto> GetUpdateImpactAsync(Guid id, CreateUpdateAttendanceGroupDto input) => _service.GetUpdateImpactAsync(id, input);

    [HttpGet("{id}/version")]
    public Task<AttendanceGroupDto> GetVersionAsync(Guid id, [FromQuery] DateOnly? date) => _service.GetVersionAsync(id, date);

    [HttpDelete("{id}/version")]
    public Task<ListResultDto<SkippedPeriodDto>> DeleteVersionAsync(Guid id, [FromQuery] DateOnly? effectiveFrom, [FromQuery] bool undatedVersion = false) => _service.DeleteVersionAsync(id, effectiveFrom, undatedVersion);
}
