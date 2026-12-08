using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;

namespace JcStack.Attendance.Sync;

/// <summary>各类审批单里承载事由、类别、地点、目的地的控件 ID；每个字段可配多个，按顺序取第一个有值的。</summary>
public sealed record ApprovalFieldMap(
    IReadOnlyList<string> LeaveReason, IReadOnlyList<string> LeaveCategory,
    IReadOnlyList<string> OutingReason, IReadOnlyList<string> OutingLocation,
    IReadOnlyList<string> TripReason, IReadOnlyList<string> TripDestination,
    IReadOnlyList<string> MakeupReason)
{
    /// <summary>每个字段最多配置的控件数（技术上限）。</summary>
    public const int MaxControlsPerField = 5;
    /// <summary>控件 ID 的最大长度（技术上限）。</summary>
    public const int MaxControlIdLength = 64;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static readonly ApprovalFieldMap Empty = new([], [], [], [], [], [], []);

    /// <summary>空白即无映射；缺的键视为空数组；格式或取值不合规抛 WeComApprovalFieldsInvalid。</summary>
    public static ApprovalFieldMap Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        ApprovalFieldMap? raw;
        try { raw = JsonSerializer.Deserialize<ApprovalFieldMap>(json, JsonOptions); }
        catch (JsonException ex) { throw Invalid(ex.Message); }
        if (raw is null) return Empty;
        return Normalize(raw.LeaveReason, raw.LeaveCategory, raw.OutingReason, raw.OutingLocation, raw.TripReason, raw.TripDestination, raw.MakeupReason);
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>去首尾空白、空项与重复项（保序），并校验数量与长度上限；null 视为空。</summary>
    public static ApprovalFieldMap Normalize(
        IReadOnlyList<string>? leaveReason, IReadOnlyList<string>? leaveCategory,
        IReadOnlyList<string>? outingReason, IReadOnlyList<string>? outingLocation,
        IReadOnlyList<string>? tripReason, IReadOnlyList<string>? tripDestination,
        IReadOnlyList<string>? makeupReason)
        => new(Clean(leaveReason, nameof(LeaveReason)), Clean(leaveCategory, nameof(LeaveCategory)),
            Clean(outingReason, nameof(OutingReason)), Clean(outingLocation, nameof(OutingLocation)),
            Clean(tripReason, nameof(TripReason)), Clean(tripDestination, nameof(TripDestination)),
            Clean(makeupReason, nameof(MakeupReason)));

    private static IReadOnlyList<string> Clean(IReadOnlyList<string>? ids, string field)
    {
        var cleaned = (ids ?? []).Select(id => id?.Trim() ?? "").Where(id => id.Length > 0).Distinct().ToList();
        if (cleaned.Count > MaxControlsPerField) throw Invalid($"{field} 最多配置 {MaxControlsPerField} 个控件");
        if (cleaned.Any(id => id.Length > MaxControlIdLength)) throw Invalid($"{field} 的控件 ID 不能超过 {MaxControlIdLength} 个字符");
        return cleaned;
    }

    private static BusinessException Invalid(string detail)
        => new BusinessException(AttendanceErrorCodes.WeComApprovalFieldsInvalid).WithData("Detail", detail);
}
