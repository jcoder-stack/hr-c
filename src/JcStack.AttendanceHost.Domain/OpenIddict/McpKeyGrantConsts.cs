namespace JcStack.AttendanceHost.OpenIddict;

/// <summary>MCP 拿个人密钥换 access token 的扩展授权；seed 与授权处理器共用。</summary>
public static class McpKeyGrantConsts
{
    public const string GrantType = "urn:hrc:mcp-key";
    public const string KeyParameter = "mcp_key";

    /// <summary>令牌里记是哪一把密钥换来的，MCP 审计用。</summary>
    public const string KeyIdClaim = "mcp_key";
}
