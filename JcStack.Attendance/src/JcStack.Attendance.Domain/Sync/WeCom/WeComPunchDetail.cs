using System;

namespace JcStack.Attendance.Sync;

/// <summary>一条打卡明细，带地点、WiFi 与设备；<paramref name="ScheduledUtc"/> 为排班要求的打卡时刻，接口不给或为 0 时为 null。</summary>
public sealed record WeComPunchDetail(
    string GroupName,
    string CheckinType,
    string ExceptionType,
    DateTime CheckinTimeUtc,
    DateTime? ScheduledUtc,
    string LocationTitle,
    string LocationDetail,
    string WifiName,
    string DeviceId,
    string Notes);
