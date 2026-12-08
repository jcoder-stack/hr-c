using System.Collections.Generic;
using System.IO;
using MiniExcelLibs;

namespace JcStack.Attendance;

/// <summary>自有模板没有企微导出那样的固定样例文件，测试直接按列名拼一个工作簿。</summary>
public static class TemplateWorkbook
{
    public static MemoryStream Build(string sheetName, params Dictionary<string, object?>[] rows)
    {
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, new Dictionary<string, object> { [sheetName] = new List<Dictionary<string, object?>>(rows) });
        stream.Position = 0;
        return stream;
    }
}
