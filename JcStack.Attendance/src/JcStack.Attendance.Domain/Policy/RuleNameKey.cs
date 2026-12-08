using System.Text;

namespace JcStack.Attendance.Policy;

/// <summary>
/// 规则名的对应键。企微按考勤机所在楼层把同一考勤组拆成几条规则（「（二）」「（三四）」），
/// 中间括号里的说明又会随版本改，所以括号及其中内容不参与对应；比较时不区分大小写。
/// </summary>
public static class RuleNameKey
{
    /// <summary>去掉全角、半角括号及其中内容（含嵌套、多段），再去掉所有空白。未闭合的左括号视为括到末尾。</summary>
    public static string Normalize(string name)
    {
        var key = new StringBuilder(name.Length);
        var depth = 0;
        foreach (var c in name)
        {
            if (IsOpen(c)) { depth++; continue; }
            if (IsClose(c)) { if (depth > 0) depth--; continue; }
            if (depth == 0 && !char.IsWhiteSpace(c)) key.Append(c);
        }
        return key.ToString();
    }

    /// <summary>规则名为空时无需查对应表，供调用方短路预过滤。</summary>
    public static bool HasRuleName(string? name) => !string.IsNullOrWhiteSpace(name);

    /// <summary>名称里有括号即视为完整名称登记：只与原名相同的规则对应，优先于去括号键。</summary>
    public static bool IsExact(string name)
    {
        foreach (var c in name)
            if (IsOpen(c) || IsClose(c)) return true;
        return false;
    }

    private static bool IsOpen(char c) => c is '(' or '（';
    private static bool IsClose(char c) => c is ')' or '）';
}
