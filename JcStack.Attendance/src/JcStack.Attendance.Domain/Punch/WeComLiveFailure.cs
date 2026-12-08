namespace JcStack.Attendance.Punch;

public enum WeComLiveFailureKind { Other = 0, RateLimited = 1, IpNotAllowed = 2, Unreachable = 3, Unreadable = 4 }

/// <summary>企微接口失败的归类。只留错误码，不带企微返回的文字，免得把不该给 HR 看的内容带出去。</summary>
public sealed record WeComLiveFailure(WeComLiveFailureKind Kind, string Code)
{
    /// <summary>detail 形如「接口名 错误码 错误文字」，错误码是第二段；网络、超时、HTTP 状态与解析失败没有企微错误码，归为各自的类别，不展示码。</summary>
    public static WeComLiveFailure Classify(string? detail)
    {
        var parts = (detail ?? "").Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
        var code = parts.Length > 1 ? parts[1] : "unknown";
        if (code == "HTTP" && parts.Length > 2) code = "HTTP " + parts[2];
        var kind = code switch
        {
            "45009" or "45011" or "45033" => WeComLiveFailureKind.RateLimited,
            "60020" => WeComLiveFailureKind.IpNotAllowed,
            "network" or "timeout" => WeComLiveFailureKind.Unreachable,
            _ when code.StartsWith("HTTP", System.StringComparison.Ordinal) => WeComLiveFailureKind.Unreachable,
            "invalid" => WeComLiveFailureKind.Unreadable,
            _ => WeComLiveFailureKind.Other
        };
        return new WeComLiveFailure(kind, code);
    }
}
