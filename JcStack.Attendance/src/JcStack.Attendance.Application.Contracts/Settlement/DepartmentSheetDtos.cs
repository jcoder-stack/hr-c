using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

public class DepartmentSheetDto : EntityDto<Guid>
{
    public string Name { get; set; } = default!;
    public string Title { get; set; } = default!;
    public int SortOrder { get; set; }
}

public class CreateUpdateDepartmentSheetDto
{
    /// <summary>导出时的工作表名。</summary>
    [Required]
    [StringLength(31)]
    public string Name { get; set; } = default!;
    /// <summary>标题行里年月之后的文字。</summary>
    [Required]
    [StringLength(AttendanceConsts.MaxNameLength)]
    public string Title { get; set; } = default!;
    public int SortOrder { get; set; }
}

/// <summary>本周期在用的一张文员表及其归并去向。</summary>
public class DepartmentSheetSourceDto
{
    public string FileName { get; set; } = default!;
    public string SheetName { get; set; } = default!;
    /// <summary>文员表自己的标题。</summary>
    public string Title { get; set; } = "";
    public int People { get; set; }
    /// <summary>文员表里自己分了几块。</summary>
    public int Blocks { get; set; }
    /// <summary>并进哪张部门考勤表；为空即未归并，导出时单独成表。</summary>
    public Guid? DepartmentSheetId { get; set; }
    public string? BlockTitle { get; set; }
    public int SortOrder { get; set; }
    /// <summary>这条指定是沿用更早周期的，本周期还没改过。</summary>
    public bool Inherited { get; set; }
}

public class DepartmentSheetPlanDto
{
    /// <summary>导出的工作表名。</summary>
    public string Name { get; set; } = default!;
    public string Title { get; set; } = default!;
    /// <summary>为假表示这张表来自没有归并的文员表。</summary>
    public bool Merged { get; set; }
    public int Blocks { get; set; }
    public int People { get; set; }
}

public class DepartmentSheetSetupDto
{
    public string PeriodCode { get; set; } = default!;
    public List<DepartmentSheetDto> Sheets { get; set; } = new();
    public List<DepartmentSheetSourceDto> Sources { get; set; } = new();
    /// <summary>按现在的指定会导出的表，顺序即工作簿里的顺序。</summary>
    public List<DepartmentSheetPlanDto> Plans { get; set; } = new();
}

public class AssignDepartmentSheetSourceDto
{
    [Required]
    public string FileName { get; set; } = default!;
    [Required(AllowEmptyStrings = true)]
    public string SheetName { get; set; } = "";
    public Guid? DepartmentSheetId { get; set; }
    [StringLength(AttendanceConsts.MaxNameLength)]
    public string? BlockTitle { get; set; }
    public int SortOrder { get; set; }
}

public class AssignDepartmentSheetSourcesInput
{
    public List<AssignDepartmentSheetSourceDto> Sources { get; set; } = new();
}

public class ExportDepartmentSheetsInput
{
    /// <summary>只导这几张（<see cref="DepartmentSheetPlanDto.Name"/>）；为空导全部。</summary>
    public List<string> Names { get; set; } = new();
    /// <summary>「说明」里的待处理人数、天数按这组对比项数，与一线工作台一致。</summary>
    public FrontlineCompareItems CompareItems { get; set; } = FrontlineCompareItems.Default;
}
