using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Directory;

/// <summary>员工部门在各处显示文本的统一格式：一个人可能挂多个部门，各自的根到叶路径以「/」连接，
/// 多个部门再以「；」连接；这样异常清单、导出、汇总快照与员工详情读到的是同一段文字。</summary>
public static class DepartmentPathText
{
    /// <summary>部门树本应无环，这里只是防止脏数据把查询拖入死循环。</summary>
    private const int MaxDepth = 32;

    /// <summary>某部门从根到叶的名称序列。</summary>
    public static IReadOnlyList<string> Path(Guid departmentId, IReadOnlyDictionary<Guid, Department> departments)
    {
        var path = new List<string>();
        Guid? current = departmentId;
        var depth = 0;
        while (current is { } id && departments.TryGetValue(id, out var department) && depth < MaxDepth)
        {
            path.Insert(0, department.Name);
            current = department.ParentId;
            depth++;
        }
        return path;
    }

    /// <summary>路径唯一段是公司也保留——去掉就没有可显示的内容了；多段时首段若是公司则去掉，公司对全员统一，显示出来只是噪音。</summary>
    public static IReadOnlyList<string> Segments(IReadOnlyList<string> path)
        => path.Count > 1 && path[0].EndsWith("公司", StringComparison.Ordinal) ? path.Skip(1).ToList() : path;

    public static string Format(IReadOnlyList<string> path) => string.Join("/", Segments(path));

    /// <summary>把一个人的多条部门路径连成一行；超过 <paramref name="maxLength"/> 时保留能完整放下的前几条整条路径，
    /// 末尾追加「等 N 个」（N 为路径总数），不在某条路径中间截断。</summary>
    public static string? Join(IEnumerable<IReadOnlyList<string>> paths, int maxLength = AttendanceConsts.MaxDepartmentPathsLength)
    {
        var formatted = paths.Select(Format).Where(s => s.Length > 0).ToList();
        if (formatted.Count == 0) return null;

        var full = string.Join("；", formatted);
        if (full.Length <= maxLength) return full;

        var suffix = $"等 {formatted.Count} 个";
        for (var k = formatted.Count - 1; k >= 0; k--)
        {
            var candidate = k == 0 ? suffix : string.Join("；", formatted.Take(k)) + "；" + suffix;
            if (candidate.Length <= maxLength) return candidate;
        }
        return suffix;
    }

    /// <summary>一名员工的全部部门（按企微导出顺序）连成一行显示文本；没有部门返回 null。</summary>
    public static string? Join(Employee employee, IReadOnlyDictionary<Guid, Department> departments, int maxLength = AttendanceConsts.MaxDepartmentPathsLength)
        => Join(employee.DepartmentIdsInOrder().Select(id => Path(id, departments)), maxLength);
}
