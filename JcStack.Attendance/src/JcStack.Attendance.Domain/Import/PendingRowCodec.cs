using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp;

namespace JcStack.Attendance.Import;

/// <summary>
/// 暂存行的 JSON 编解码。打卡行与规则快照同属 <see cref="ImportKind.Punch"/>，所以载荷统一包一层
/// <c>{"t":"row"|"snapshot","v":{...}}</c>，重放时据 <c>t</c> 分辨。
/// </summary>
public static class PendingRowCodec
{
    private const string RowTag = "row";
    private const string SnapshotTag = "snapshot";

    public static string Encode(object row)
    {
        Check.NotNull(row, nameof(row));
        var tag = row is PunchSnapshotRow ? SnapshotTag : RowTag;
        var value = JsonSerializer.SerializeToNode(row, row.GetType(), (JsonSerializerOptions?)null);
        return new JsonObject { ["t"] = tag, ["v"] = value }.ToJsonString();
    }

    public static bool IsSnapshot(string payload) => TagOf(payload) == SnapshotTag;

    /// <summary>概况快照是规则观察，不是打卡：暂存行数展示给 HR 时都不计它，口径统一在这里。</summary>
    public static bool IsCountedRow(ImportKind kind, string payload) => !(kind == ImportKind.Punch && IsSnapshot(payload));

    /// <summary>审批暂存行的日期全部早于花名册起点（结束日期 &lt; 起点）；打卡行与没有起点时恒为否。</summary>
    public static bool IsBeforeRosterStart(ImportKind kind, string payload, DateOnly? rosterStart)
    {
        if (rosterStart == null) return false;
        var to = kind switch
        {
            ImportKind.Leave => ApprovalRowRange.Of(DecodeApproval<LeaveRow>(payload)).To,
            ImportKind.Outing => ApprovalRowRange.Of(DecodeApproval<OutingRow>(payload)).To,
            ImportKind.BusinessTrip => ApprovalRowRange.Of(DecodeApproval<BusinessTripRow>(payload)).To,
            ImportKind.Makeup => ApprovalRowRange.Of(DecodeApproval<MakeupRow>(payload)).To,
            _ => (DateOnly?)null
        };
        return to < rosterStart;
    }

    /// <summary>展示给 HR 的行数口径：不计概况快照，也不计早于花名册起点、绑定时不会补入的审批行。</summary>
    public static bool IsCountedRow(ImportKind kind, string payload, DateOnly? rosterStart)
        => IsCountedRow(kind, payload) && !IsBeforeRosterStart(kind, payload, rosterStart);

    public static PunchRow DecodePunch(string payload) => Decode<PunchRow>(payload, RowTag);

    public static PunchSnapshotRow DecodeSnapshot(string payload) => Decode<PunchSnapshotRow>(payload, SnapshotTag);

    public static TRow DecodeApproval<TRow>(string payload) where TRow : IApprovalRow => Decode<TRow>(payload, RowTag);

    private static string? TagOf(string payload) => Parse(payload)["t"]?.GetValue<string>();

    private static JsonObject Parse(string payload)
        => JsonNode.Parse(Check.NotNullOrWhiteSpace(payload, nameof(payload))) as JsonObject
           ?? throw new InvalidOperationException("暂存行载荷不是 JSON 对象");

    private static T Decode<T>(string payload, string expectedTag)
    {
        var node = Parse(payload);
        var tag = node["t"]?.GetValue<string>();
        if (tag != expectedTag) throw new InvalidOperationException($"暂存行载荷类型为 {tag}，期望 {expectedTag}");
        var value = node["v"].Deserialize<T>((JsonSerializerOptions?)null);
        return value ?? throw new InvalidOperationException("暂存行载荷缺少行数据");
    }
}
