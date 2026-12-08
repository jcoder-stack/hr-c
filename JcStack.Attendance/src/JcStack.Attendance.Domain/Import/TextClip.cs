namespace JcStack.Attendance.Import;

/// <summary>企微导出的自由文本字段长度不受控，超限时按边界截断而非让整批因单行超长失败。</summary>
public static class TextClip
{
    public static string? Clip(string? value, int max)
        => value != null && value.Length > max ? value[..max] : value;
}
