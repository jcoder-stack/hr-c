using System.Collections.Generic;
using System.IO;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>读补卡表的「批量补卡」工作表（没有就读第一张）。</summary>
public class BulkMakeupWorkbookReader : ITransientDependency
{
    public virtual List<BulkMakeupRow> Read(Stream stream)
        => BulkMakeupSheet.Parse(SheetGrid.Read(stream, BulkMakeupSheet.SheetName,
            reason => new BusinessException(AttendanceErrorCodes.BulkMakeupSheetInvalid).WithData("Reason", reason)));
}
