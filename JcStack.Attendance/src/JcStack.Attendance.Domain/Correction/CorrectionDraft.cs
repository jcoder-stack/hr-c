using System;
using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Correction;

/// <summary>还没落库的一条纠正。预览与新建走同一份草稿，避免「预览的」和「存下的」是两套字段。</summary>
public sealed record CorrectionDraft(Guid EmployeeId, DateOnly DateFrom, DateOnly DateTo, CorrectionPayload Payload, string Reason);

/// <summary>预览里的一天：套用草稿前后的生效结果。</summary>
public sealed record CorrectionPreviewDay(DateOnly Date, DayFigures Before, DayFigures After);
