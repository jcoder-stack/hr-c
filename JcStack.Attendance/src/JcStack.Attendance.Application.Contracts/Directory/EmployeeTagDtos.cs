using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Directory;

[Serializable]
public class EmployeeTagDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public string Name { get; set; } = null!;
    public int? ExternalTagId { get; set; }
    public TagSource Source { get; set; }
    public bool IsActive { get; set; }
    public string? Description { get; set; }

    /// <summary>标签现在覆盖多少在职员工。建分配规则前要先看得见这个数。</summary>
    public int MemberCount { get; set; }

    /// <summary>有几条分配规则指向这个标签。不为零时不能删。</summary>
    public int RuleCount { get; set; }
}

[Serializable]
public class CreateUpdateEmployeeTagDto : ExtensibleObject
{
    [Required]
    public string Name { get; set; } = null!;

    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
}

[Serializable]
/// <summary><see cref="PagedAndSortedResultRequestDto.Sorting"/> 只认 name、isActive、description、creationTime（可带 desc），其余值回落到默认序。</summary>
public class GetEmployeeTagListInput : PagedAndSortedResultRequestDto
{
    public string? Filter { get; set; }
    public bool ActiveOnly { get; set; }
}

/// <summary>标签的一条成员行：一名员工，或一个部门。二者恰有一个。</summary>
[Serializable]
public class EmployeeTagMemberDto : EntityDto<Guid>
{
    public Guid? EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? WeComAccount { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    public bool IncludeSubDepartments { get; set; }

    /// <summary>部门成员行覆盖到的在职员工数；员工成员行恒为 1。</summary>
    public int CoveredCount { get; set; }
}

[Serializable]
public class EmployeeTagMembersDto
{
    public List<EmployeeTagMemberDto> Rows { get; set; } = new();

    /// <summary>展开去重后的在职员工，即这个标签实际覆盖的人。</summary>
    public List<TaggedEmployeeDto> Employees { get; set; } = new();
}

[Serializable]
public class TaggedEmployeeDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? DepartmentName { get; set; }

    /// <summary>被直接点名，而不是靠部门成员行带进来的。去掉部门行时他会留下。</summary>
    public bool Named { get; set; }

    /// <summary>这个人还落在哪些别的在用标签里。随成员一起下发，不另发一次按 id 反查的请求——
    /// 那个请求的 URL 每人约 50 字符，覆盖上百人的标签会撞上请求行长度上限。</summary>
    public List<string> AlsoInTags { get; set; } = new();
}

/// <summary>按员工反查标签，供员工页与成员列表的「他还在哪些标签里」使用。
/// 前端不自己拉全部标签成员来求交集——那是 N+1，且展开口径会与后端分叉。</summary>
[Serializable]
public class GetTagsByEmployeesInput
{
    public List<Guid> EmployeeIds { get; set; } = new();
}

[Serializable]
public class EmployeeTagsDto
{
    public Guid EmployeeId { get; set; }
    public List<TaggedByDto> Tags { get; set; } = new();
}

[Serializable]
public class TaggedByDto
{
    public Guid TagId { get; set; }
    public string Name { get; set; } = null!;

    /// <summary>被标签直接点名，而不是靠部门成员行带进来的。</summary>
    public bool Named { get; set; }
}

/// <summary>一次加一批人。逐个调的话，每加一个人都要重新对账一遍分配、再入队一次排班重排——
/// 三十个人就是三十轮，界面也要等三十个来回。</summary>
[Serializable]
public class AddTagEmployeesDto
{
    [Required]
    public List<Guid> EmployeeIds { get; set; } = new();
}

[Serializable]
public class AddTagDepartmentDto
{
    [Required]
    public Guid DepartmentId { get; set; }

    public bool IncludeSubDepartments { get; set; }
}

/// <summary>一次移出一批成员行。逐个移出时，剩下的人被分到哪个组可能与一起移出不同，所以整批只预览、只对账一次。</summary>
[Serializable]
public class RemoveTagMembersDto
{
    [Required]
    [MinLength(1)]
    public List<Guid> MemberIds { get; set; } = new();
}
