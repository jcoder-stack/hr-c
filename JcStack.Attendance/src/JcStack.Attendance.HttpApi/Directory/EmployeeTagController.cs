using System;
using System.Threading.Tasks;
using JcStack.Attendance.Schedule;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/employee-tags")]
public class EmployeeTagController : AttendanceController, IEmployeeTagAppService
{
    private readonly IEmployeeTagAppService _service;

    public EmployeeTagController(IEmployeeTagAppService service) => _service = service;

    [HttpGet("{id}")]
    public Task<EmployeeTagDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<EmployeeTagDto>> GetListAsync([FromQuery] GetEmployeeTagListInput input) => _service.GetListAsync(input);

    [HttpPost]
    public Task<EmployeeTagDto> CreateAsync(CreateUpdateEmployeeTagDto input) => _service.CreateAsync(input);

    [HttpPut("{id}")]
    public Task<EmployeeTagDto> UpdateAsync(Guid id, CreateUpdateEmployeeTagDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpGet("by-employees")]
    public Task<ListResultDto<EmployeeTagsDto>> GetByEmployeesAsync([FromQuery] GetTagsByEmployeesInput input) => _service.GetByEmployeesAsync(input);

    [HttpGet("{id}/members")]
    public Task<EmployeeTagMembersDto> GetMembersAsync(Guid id) => _service.GetMembersAsync(id);

    [HttpPost("{id}/members/employees")]
    public Task<EmployeeTagMembersDto> AddEmployeesAsync(Guid id, AddTagEmployeesDto input) => _service.AddEmployeesAsync(id, input);

    [HttpPost("{id}/members/departments")]
    public Task<EmployeeTagMembersDto> AddDepartmentAsync(Guid id, AddTagDepartmentDto input) => _service.AddDepartmentAsync(id, input);

    [HttpDelete("{id}/members/{memberId}")]
    public Task<EmployeeTagMembersDto> RemoveMemberAsync(Guid id, Guid memberId) => _service.RemoveMemberAsync(id, memberId);

    [HttpPost("{id}/members/remove")]
    public Task<EmployeeTagMembersDto> RemoveMembersAsync(Guid id, RemoveTagMembersDto input) => _service.RemoveMembersAsync(id, input);

    [HttpPost("{id}/members/remove/preview")]
    public Task<ExpansionPlanDto> PreviewRemoveMembersAsync(Guid id, RemoveTagMembersDto input) => _service.PreviewRemoveMembersAsync(id, input);

    [HttpPost("{id}/members/employees/preview")]
    public Task<ExpansionPlanDto> PreviewAddEmployeesAsync(Guid id, AddTagEmployeesDto input) => _service.PreviewAddEmployeesAsync(id, input);

    [HttpPost("{id}/members/departments/preview")]
    public Task<ExpansionPlanDto> PreviewAddDepartmentAsync(Guid id, AddTagDepartmentDto input) => _service.PreviewAddDepartmentAsync(id, input);

    [HttpPost("{id}/members/{memberId}/remove/preview")]
    public Task<ExpansionPlanDto> PreviewRemoveMemberAsync(Guid id, Guid memberId) => _service.PreviewRemoveMemberAsync(id, memberId);

    [HttpPost("{id}/update/preview")]
    public Task<ExpansionPlanDto> PreviewUpdateAsync(Guid id, CreateUpdateEmployeeTagDto input) => _service.PreviewUpdateAsync(id, input);
}
