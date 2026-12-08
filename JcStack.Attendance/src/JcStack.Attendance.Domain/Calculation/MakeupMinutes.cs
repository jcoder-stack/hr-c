using System;
using System.Collections.Generic;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>补卡按分钟对打卡：打卡来源（补卡生成 / 企微明细）与企微的「(补卡)」「失效」标记都不可靠，只认审批单上的补卡时间。</summary>
public sealed record MakeupMinutes(IReadOnlySet<DateTime> Approved, IReadOnlySet<DateTime> Unapproved)
{
    public static readonly MakeupMinutes None = new(new HashSet<DateTime>(), new HashSet<DateTime>());

    /// <summary>同一分钟里只要有一张已通过的补卡（撤销后原样重提很常见），这一分钟就只算已通过。</summary>
    public static MakeupMinutes From(IEnumerable<MakeupRequest> makeups)
    {
        var approved = new HashSet<DateTime>();
        var unapproved = new HashSet<DateTime>();
        foreach (var m in makeups)
            (m.Status == ImportedRequestStatus.Approved ? approved : unapproved).Add(Of(m.PunchTimeUtc));
        unapproved.ExceptWith(approved);
        return new MakeupMinutes(approved, unapproved);
    }

    public static DateTime Of(DateTime utc) => new(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);

    /// <summary>落在未通过补卡那一分钟的卡不计入。企微管理员校准的卡例外：员工补卡没批、管理员改用校准补上同一分钟很常见，校准卡是企微认的卡。</summary>
    public static bool DropsAsUnapproved(IReadOnlySet<DateTime> unapproved, PunchRecord punch)
        => punch.WeComMark != WeComPunchMark.Calibrated && unapproved.Contains(Of(punch.PunchTimeUtc));
}
