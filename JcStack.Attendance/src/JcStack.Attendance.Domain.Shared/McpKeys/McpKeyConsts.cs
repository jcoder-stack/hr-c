namespace JcStack.Attendance.McpKeys;

public static class McpKeyConsts
{
    /// <summary>明文前缀；MCP 按它区分密钥与 OAuth 令牌。</summary>
    public const string KeyPrefix = "hrc_";

    /// <summary>SHA-256 的小写十六进制长度。</summary>
    public const int HashLength = 64;

    /// <summary>列表与日志里用来辨认密钥的明文前几位（含 hrc_）。</summary>
    public const int PrefixLength = 12;
}
