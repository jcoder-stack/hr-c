using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Schedule;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Authorize(AttendancePermissions.Departments.Default)]
public class DepartmentAppService : AttendanceAppService, IDepartmentAppService
{
    private readonly IDepartmentRepository _repository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly IAssignmentRuleRepository _ruleRepository;
    private readonly IEmployeeTagMemberRepository _tagMemberRepository;

    public DepartmentAppService(IDepartmentRepository repository, IEmployeeRepository employeeRepository, IAssignmentRuleRepository ruleRepository,
        IEmployeeTagMemberRepository tagMemberRepository)
    {
        _repository = repository;
        _employeeRepository = employeeRepository;
        _ruleRepository = ruleRepository;
        _tagMemberRepository = tagMemberRepository;
    }

    public virtual async Task<DepartmentDto> GetAsync(Guid id)
        => ObjectMapper.Map<Department, DepartmentDto>(await _repository.GetAsync(id));

    public virtual async Task<ListResultDto<DepartmentDto>> GetListAsync(GetDepartmentListInput input)
    {
        var list = await _repository.GetListByKeywordAsync(input.Filter);
        return new ListResultDto<DepartmentDto>(ObjectMapper.Map<List<Department>, List<DepartmentDto>>(list));
    }

    [Authorize(AttendancePermissions.Departments.Update)]
    public virtual async Task<DepartmentDto> UpdateAsync(Guid id, UpdateDepartmentDto input)
    {
        var department = await _repository.GetAsync(id);
        department.SetCode(input.Code);
        await _repository.UpdateAsync(department, autoSave: true);
        return ObjectMapper.Map<Department, DepartmentDto>(department);
    }

    [Authorize(AttendancePermissions.Departments.Delete)]
    public virtual async Task DeleteAsync(Guid id)
    {
        await EnsureNotOccupiedAsync(id);
        await _repository.DeleteAsync(id);
    }

    /// <summary>部门是软删，删完员工的部门归属行仍指向这一行，月报与异常清单的部门名会变空、子部门会挂在一个不存在的上级下，
    /// 界面上看不出发生过什么。三种占用任一成立就拒绝，数量一并带出来，HR 才知道要先迁走什么。</summary>
    private async Task EnsureNotOccupiedAsync(Guid id)
    {
        var employees = await _employeeRepository.GetCountAsync(null, id, EmployeeStatus.Active);
        var children = await _repository.GetChildCountAsync(id);
        // 标签的部门成员行也算引用：软删之后那一行还指着这个部门，标签会悄悄少覆盖一批人，界面上看不出发生过什么
        var rules = await _ruleRepository.GetCountByDepartmentAsync(id)
                  + (await _tagMemberRepository.GetListByDepartmentsAsync(new[] { id })).Count;
        if (employees + children + rules > 0)
            throw new BusinessException(AttendanceErrorCodes.DepartmentInUse)
                .WithData("EmployeeCount", employees).WithData("ChildCount", children).WithData("RuleCount", rules);
    }
}
