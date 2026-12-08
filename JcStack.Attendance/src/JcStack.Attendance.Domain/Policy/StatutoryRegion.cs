using System;

namespace JcStack.Attendance.Policy;

/// <summary>法定节假日法域的比较规则，取数与自动填充共用。</summary>
public static class StatutoryRegion
{
    /// <summary>宽松匹配：设置里写 zh-CN、zh-Hans 或 zh 都指同一套中国法定节假日，所以只比语言部分。</summary>
    public static bool Matches(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
           || string.Equals(a.Split('-')[0], b.Split('-')[0], StringComparison.OrdinalIgnoreCase);
}
