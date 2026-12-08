using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>HR 自维护花名册的一行。档案号只做记录，可能重复、空缺或被 HR 重新编号，不参与识别；同一人只按姓名识别。DepartmentSegments 已跳过空的层级；FirstLevelDepartmentEmpty 表示一级部门为空、MiddleLevelDepartmentEmpty 表示二级为空而三级有值（三级会直接挂到上一级下），导入时都要提醒 HR。
/// DepartmentSegments 为空且 FirstLevelDepartmentEmpty 为 false 表示不改员工部门。
/// PayMark 为 null 表示花名册没有计薪方式那四列（不改员工）；HasLaborEntityColumn 为 false 表示没有劳动关系主体列（不改员工）。</summary>
public sealed record HrRosterRow(int RowNo, string? ArchiveNo, string Name, string? Gender, string? Factory, IReadOnlyList<string> DepartmentSegments,
    string? Title, string? Grade, string? GroupName, DateOnly HireDate, DateOnly? LeaveDate, bool FirstLevelDepartmentEmpty = false, bool MiddleLevelDepartmentEmpty = false,
    HrRosterPayMark? PayMark = null, string? LaborEntity = null, bool HasLaborEntityColumn = false);

public sealed record HrRosterParseResult(IReadOnlyList<HrRosterRow> Rows, IReadOnlyList<ImportRowError> Errors) : ImportParseResultBase(Errors);
