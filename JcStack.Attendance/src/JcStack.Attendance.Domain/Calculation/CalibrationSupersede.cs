using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Punch;

namespace JcStack.Attendance.Calculation;

/// <summary>企微管理员校准一张卡时，原始卡留在明细里标「失效」。同一天同一侧（上班 / 下班）有校准卡时，
/// 这一侧的失效卡以校准卡为准、不参与核算；另一侧和没有校准的失效卡，失效原因各异，照常参与。</summary>
public static class CalibrationSupersede
{
    public static IReadOnlySet<Guid> Resolve(IEnumerable<PunchRecord> punchesInWindow)
    {
        var punches = punchesInWindow.ToList();
        var calibratedSides = punches.Where(p => p.WeComMark == WeComPunchMark.Calibrated && p.WeComSide != null)
            .Select(p => p.WeComSide!.Value).ToHashSet();
        if (calibratedSides.Count == 0) return new HashSet<Guid>();
        return punches.Where(p => p.WeComMark == WeComPunchMark.Invalid && p.WeComSide is { } side && calibratedSides.Contains(side))
            .Select(p => p.Id).ToHashSet();
    }
}
