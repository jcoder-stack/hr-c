using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using JcStack.Attendance.Request;
using Volo.Abp;

namespace JcStack.Attendance.Import;

/// <summary>企微「请假类型」文本 → LeaveType。存为 Setting JSON，键为企微原文。</summary>
public static class LeaveTypeMap
{
    public static readonly IReadOnlyDictionary<string, LeaveType> Default = new Dictionary<string, LeaveType>
    {
        ["事假"] = LeaveType.Personal, ["年假"] = LeaveType.Annual, ["病假"] = LeaveType.Sick, ["丧假"] = LeaveType.Bereavement,
        ["工伤假"] = LeaveType.WorkInjury, ["陪产假"] = LeaveType.Paternity, ["婚假"] = LeaveType.Marriage, ["产假"] = LeaveType.Maternity,
        ["调休假"] = LeaveType.CompensatoryTime, ["公司年假"] = LeaveType.CompanyAnnual
    };

    public static string Serialize(IReadOnlyDictionary<string, LeaveType> map)
        => JsonSerializer.Serialize(map.ToDictionary(kv => kv.Key, kv => kv.Value.ToString()));

    /// <summary>值必须是 LeaveType 名称，否则 LeaveTypeMapInvalid。</summary>
    public static IReadOnlyDictionary<string, LeaveType> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        Dictionary<string, string>? raw;
        try { raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException ex) { throw new BusinessException(AttendanceErrorCodes.LeaveTypeMapInvalid).WithData("Value", ex.Message); }
        var result = new Dictionary<string, LeaveType>();
        foreach (var (key, value) in raw ?? new())
        {
            if (!Enum.TryParse<LeaveType>(value, ignoreCase: true, out var type) || !Enum.IsDefined(typeof(LeaveType), type))
                throw new BusinessException(AttendanceErrorCodes.LeaveTypeMapInvalid).WithData("Value", $"{key} → {value}");
            result[key.Trim()] = type;
        }
        return result;
    }
}
