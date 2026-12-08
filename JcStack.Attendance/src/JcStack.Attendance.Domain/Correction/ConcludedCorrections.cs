using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Correction;

/// <summary>HR 已经对这天下过结论的纠正：确认无误、豁免判定、以文员为准、以系统为准。批量补卡与批量豁免旷工都不再列出这些天。</summary>
public static class ConcludedCorrections
{
    public static readonly IReadOnlySet<CorrectionKind> Kinds = new HashSet<CorrectionKind>
        { CorrectionKind.Confirm, CorrectionKind.ExcuseDay, CorrectionKind.ClerkDay, CorrectionKind.KeepSystem };

    /// <summary>生效中的这类纠正盖住的（员工, 日期）。</summary>
    public static HashSet<(Guid EmployeeId, DateOnly Date)> Days(IEnumerable<AttendanceCorrection> corrections)
    {
        var days = new HashSet<(Guid, DateOnly)>();
        foreach (var c in corrections.Where(c => c.Status == CorrectionStatus.Active && Kinds.Contains(c.Kind)))
            for (var d = c.DateFrom; d <= c.DateTo; d = d.AddDays(1)) days.Add((c.EmployeeId, d));
        return days;
    }
}
