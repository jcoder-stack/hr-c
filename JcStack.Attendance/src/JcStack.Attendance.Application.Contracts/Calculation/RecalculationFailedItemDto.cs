using System;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class RecalculationFailedItemDto
{
    public Guid EmployeeId { get; set; }

    /// <summary>失败员工的姓名，只在 GetAsync / AbandonAsync 回填、分页列表恒为空；员工已被删除等查不到的情况也留空。</summary>
    public string EmployeeName { get; set; } = "";

    public DateOnly Date { get; set; }
    public string ErrorCode { get; set; } = null!;
    public string Message { get; set; } = null!;
}
