using System;
using System.Globalization;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Volo.Abp;

namespace JcStack.Attendance.Correction;

/// <summary>一条纠正记录要落成的原始记录。预览与真正新建共用，保证「看到的」与「存下的」是同一套派生逻辑。</summary>
public static class CorrectionDerivation
{
    public static PunchRecord BuildPunch(Guid id, Guid? tenantId, Guid employeeId, AddPunchPayload payload, string externalRecordId, string? remark)
        => new(id, tenantId, employeeId, payload.PunchAtUtc, PunchSource.Manual, payload.Kind, externalRecordId, null, remark);

    public static ImportedRequestBase BuildRequest(Guid id, Guid? tenantId, Guid employeeId, AddRequestPayload p, string externalRecordId)
    {
        var statedText = StatedText(p.StatedDuration, p.Unit);
        switch (p.Kind)
        {
            case RequestKind.Leave:
                return new LeaveRequest(id, tenantId, employeeId, externalRecordId, null)
                    .SetDetails(p.LeaveType ?? throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", "缺少假别"),
                        null, p.Granularity, p.From, p.To, p.StartPart, p.EndPart, p.StartUtc, p.EndUtc, statedText, p.StatedDuration, p.Unit);
            case RequestKind.Outing:
                if (p.StartUtc == null || p.EndUtc == null) throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", "外出要填起止时刻");
                return new OutingRequest(id, tenantId, employeeId, externalRecordId, null)
                    .SetDetails(p.From, p.To, p.StartUtc.Value, p.EndUtc.Value, null, statedText, p.StatedDuration, p.Unit);
            case RequestKind.BusinessTrip:
                return new BusinessTripRequest(id, tenantId, employeeId, externalRecordId, null)
                    .SetDetails(p.From, p.To, p.StartPart ?? DayPart.Morning, p.EndPart ?? DayPart.Afternoon, null, statedText, p.StatedDuration, p.Unit);
            default:
                throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", $"不支持补 {p.Kind} 单");
        }
    }

    /// <summary>外部编号带 MAN- 前缀：导入按外部编号匹配，永远匹配不到手工记录。
    /// 取完整 Guid：有序 Guid 的前 12 位只是毫秒时间戳，同一毫秒的两条纠正会撞唯一索引。</summary>
    public static string ExternalRecordId(Guid correctionId) => AttendanceConsts.ManualExternalRecordPrefix + correctionId.ToString("N").ToUpperInvariant();

    private static string StatedText(decimal duration, DurationUnit unit)
        => duration.ToString("0.##", CultureInfo.InvariantCulture) + (unit == DurationUnit.Days ? "天" : "小时");
}
