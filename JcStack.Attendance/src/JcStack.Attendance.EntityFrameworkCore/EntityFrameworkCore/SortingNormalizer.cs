using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.EntityFrameworkCore;

/// <summary>
/// 把客户端传入的排序字符串限制在白名单标量字段内，供分页仓储的 OrderBy(string) 使用。
/// </summary>
/// <remarks>
/// System.Linq.Dynamic.Core 的 OrderBy(string) 会原样解析传入表达式：客户端传一段导航属性
/// 路径（如 "Segments.Count desc"）可以拼出昂贵 join，传一段不存在或非法的表达式则直接抛异常
/// 冒泡成 500。这里只认白名单里的单个字段名（可选 "desc"），其余一律回落默认排序，不抛异常。
/// </remarks>
public static class SortingNormalizer
{
    public static string Normalize(string? sorting, IReadOnlyCollection<string> allowedFields, string defaultField)
    {
        if (string.IsNullOrWhiteSpace(sorting))
        {
            return defaultField;
        }

        var parts = sorting.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var field = allowedFields.FirstOrDefault(f => f.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (field == null)
        {
            return defaultField;
        }

        return parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase) ? field + " desc" : field;
    }

    /// <summary>字段名与表达式路径不一致时用这个重载：键是客户端排序名，值是实体上的路径（如复杂类型成员 "Figures.IssueDays"）。</summary>
    public static string Normalize(string? sorting, IReadOnlyDictionary<string, string> allowedFields, string defaultPath)
    {
        if (string.IsNullOrWhiteSpace(sorting))
        {
            return defaultPath;
        }

        var parts = sorting.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var match = allowedFields.FirstOrDefault(kv => kv.Key.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (match.Value == null)
        {
            return defaultPath;
        }

        return parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase) ? match.Value + " desc" : match.Value;
    }
}
