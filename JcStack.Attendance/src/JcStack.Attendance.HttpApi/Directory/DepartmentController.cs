using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/departments")]
public class DepartmentController : AttendanceController, IDepartmentAppService
{
    private readonly IDepartmentAppService _service;

    public DepartmentController(IDepartmentAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<DepartmentDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<ListResultDto<DepartmentDto>> GetListAsync([FromQuery] GetDepartmentListInput input) => _service.GetListAsync(input);

    [HttpPut("{id}")]
    public Task<DepartmentDto> UpdateAsync(Guid id, UpdateDepartmentDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);
}
