using System;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class CalculationWarningDto
{
    public string Code { get; set; } = null!;
    public string Message { get; set; } = null!;
}
