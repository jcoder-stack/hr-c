using System;
using System.Threading.Tasks;
using JcStack.Attendance.Schedule;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Directory;

public interface IEmployeeTagAppService : IApplicationService
{
    Task<EmployeeTagDto> GetAsync(Guid id);
    Task<PagedResultDto<EmployeeTagDto>> GetListAsync(GetEmployeeTagListInput input);
    Task<EmployeeTagDto> CreateAsync(CreateUpdateEmployeeTagDto input);
    Task<EmployeeTagDto> UpdateAsync(Guid id, CreateUpdateEmployeeTagDto input);
    Task DeleteAsync(Guid id);

    Task<ListResultDto<EmployeeTagsDto>> GetByEmployeesAsync(GetTagsByEmployeesInput input);

    Task<EmployeeTagMembersDto> GetMembersAsync(Guid id);
    Task<EmployeeTagMembersDto> AddEmployeesAsync(Guid id, AddTagEmployeesDto input);
    Task<EmployeeTagMembersDto> AddDepartmentAsync(Guid id, AddTagDepartmentDto input);
    Task<EmployeeTagMembersDto> RemoveMemberAsync(Guid id, Guid memberId);
    Task<EmployeeTagMembersDto> RemoveMembersAsync(Guid id, RemoveTagMembersDto input);

    Task<ExpansionPlanDto> PreviewAddEmployeesAsync(Guid id, AddTagEmployeesDto input);
    Task<ExpansionPlanDto> PreviewAddDepartmentAsync(Guid id, AddTagDepartmentDto input);
    Task<ExpansionPlanDto> PreviewRemoveMemberAsync(Guid id, Guid memberId);
    Task<ExpansionPlanDto> PreviewRemoveMembersAsync(Guid id, RemoveTagMembersDto input);
    Task<ExpansionPlanDto> PreviewUpdateAsync(Guid id, CreateUpdateEmployeeTagDto input);
}
