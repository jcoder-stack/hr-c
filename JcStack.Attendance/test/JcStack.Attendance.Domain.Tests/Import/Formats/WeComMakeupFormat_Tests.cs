using System;
using System.IO;
using System.Linq;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Formats;

public class WeComMakeupFormat_Tests
{
    [Fact]
    public void Keeps_Every_Row_With_A_Makeup_Time_And_Copies_The_Slot_Prefix_Only()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("makeup.xlsx"));
        var result = new WeComMakeupFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Errors.ShouldBeEmpty();
        result.Rows.Count.ShouldBe(4);
        var checkOut = result.Rows.Single(r => r.Head.ExternalRecordId == "202608050002");
        checkOut.Date.ShouldBe(new DateOnly(2026, 8, 4));
        checkOut.PunchType.ShouldBe(PunchType.CheckOut);
        checkOut.SlotText.ShouldBe("下班-未打卡");
        checkOut.PunchLocal.ShouldBe(new DateTime(2026, 8, 4, 17, 35, 0));
        // 补卡班次只作复核参考：前缀不是上班 / 下班的照常导入，类型留空
        var other = result.Rows.Single(r => r.Head.ExternalRecordId == "202608050003");
        other.PunchType.ShouldBeNull();
        other.SlotText.ShouldBe("外出-未打卡");
        other.PunchLocal.ShouldBe(new DateTime(2026, 8, 6, 12, 0, 0));
        result.Rows.Single(r => r.Head.ExternalRecordId == "202608050004").Head.Status.ShouldBe(WeComApprovalStatus.Revoked);
    }

    [Fact]
    public void A_Makeup_Without_A_Slot_Keeps_Its_Time_And_Leaves_The_Type_Empty()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("makeup-no-slot.xlsx"));
        var result = new WeComMakeupFormat().Parse(new MiniExcelWeComFileReader(), stream);

        result.Errors.ShouldBeEmpty();
        var row = result.Rows.ShouldHaveSingleItem();
        row.PunchType.ShouldBeNull();
        row.SlotText.ShouldBeNull();
        row.PunchLocal.ShouldBe(new DateTime(2026, 8, 8, 9, 0, 0));
    }
}
