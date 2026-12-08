using System.Collections.Generic;
using System.IO;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Correction.BulkExcuse;

/// <summary>读豁免表的「批量豁免旷工」工作表（没有就读第一张）。</summary>
public class BulkExcuseWorkbookReader : ITransientDependency
{
    public virtual List<BulkExcuseRow> Read(Stream stream)
        => BulkExcuseSheet.Parse(SheetGrid.Read(stream, BulkExcuseSheet.SheetName, BulkExcuseSheet.Invalid));
}
