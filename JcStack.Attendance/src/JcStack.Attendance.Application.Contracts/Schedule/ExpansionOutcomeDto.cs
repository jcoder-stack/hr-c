using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>规则对账的结果：新增、调整（失效日跟随）、关闭三类分配的条数，以及逐人变化。</summary>
[Serializable]
public class ExpansionOutcomeDto
{
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Closed { get; set; }
    public List<PlannedChangeDto> Changes { get; set; } = new();
}
