using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Import.Parsing;

public class MiniExcelWeComFileReader_Tests
{
    [Fact]
    public async Task ReadSheet_Should_Reject_Workbook_With_More_Rows_Than_The_Limit()
    {
        using var stream = new MemoryStream();
        await MiniExcel.SaveAsAsync(stream, Rows(AttendanceConsts.MaxImportRows + 1));
        stream.Position = 0;

        var ex = Should.Throw<BusinessException>(() => new MiniExcelWeComFileReader().ReadSheet(stream, "Sheet1", new[] { "col1" }));

        ex.Code.ShouldBe(AttendanceErrorCodes.ImportTooManyRows);
        ex.Data["Max"].ShouldBe(AttendanceConsts.MaxImportRows);
    }

    [Fact]
    public async Task ReadSignature_Should_Reject_Workbook_With_More_Sheets_Than_The_Limit()
    {
        using var stream = new MemoryStream();
        var sheets = new Dictionary<string, object>();
        for (var i = 0; i < AttendanceConsts.MaxImportSheets + 1; i++)
            sheets[$"S{i}"] = new List<Dictionary<string, object?>> { new() { ["col1"] = "v" } };
        await MiniExcel.SaveAsAsync(stream, sheets);
        stream.Position = 0;

        var ex = Should.Throw<BusinessException>(() => new MiniExcelWeComFileReader().ReadSignature(stream));

        ex.Code.ShouldBe(AttendanceErrorCodes.ImportTooManySheets);
        ex.Data["Count"].ShouldBe(AttendanceConsts.MaxImportSheets + 1);
        ex.Data["Max"].ShouldBe(AttendanceConsts.MaxImportSheets);
    }

    private static IEnumerable<Dictionary<string, object?>> Rows(int count)
    {
        for (var i = 0; i < count; i++)
            yield return new Dictionary<string, object?> { ["col1"] = i.ToString() };
    }
}
