using System;
using System.IO;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineWorkbookReader_Tests
{
    [Fact]
    public void Reads_a_legacy_xls()
    {
        using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "OvertimeMachine", "overtime-machine.xls"));

        var grid = new OvertimeMachineWorkbookReader().Read(stream);
        var sheet = OvertimeMachineSheetParser.Parse(grid);

        sheet.PersonCount.ShouldBe(3);
        sheet.Cards.Count.ShouldBe(7);
        sheet.Cards.Select(c => c.MachineName).Distinct().OrderBy(n => n).ShouldBe(new[] { "张三", "李四" }.OrderBy(n => n));
        sheet.Cards.Count(c => c.MachineNo == "9001" && c.Date.Day == 13).ShouldBe(2);
    }
}
