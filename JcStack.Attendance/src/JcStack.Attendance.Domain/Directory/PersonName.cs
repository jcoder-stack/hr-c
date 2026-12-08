using System.Text.RegularExpressions;

namespace JcStack.Attendance.Directory;

/// <summary>企微导出的姓名常带「（已离职）」「（部门）」之类的括号注记，比对前去掉；解析器在姓名列为空时回落成账号，这种不算姓名。</summary>
public static partial class PersonName
{
    [GeneratedRegex(@"[（(][^（()）]*[)）]")]
    private static partial Regex Bracketed();

    public static string? Normalize(string? raw, string account)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var name = Bracketed().Replace(raw, "").Trim();
        return name.Length == 0 || name == account ? null : name;
    }
}
