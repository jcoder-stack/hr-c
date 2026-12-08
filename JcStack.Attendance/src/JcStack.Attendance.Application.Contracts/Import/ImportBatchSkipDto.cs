using System;

namespace JcStack.Attendance.Import;

[Serializable]
public class ImportBatchSkipDto
{
    public ImportSkipReason Reason { get; set; }
    public int Count { get; set; }
}
