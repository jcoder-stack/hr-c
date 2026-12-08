using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import.Parsing;

public class WeComPunchStatus_Tests
{
    [Theory]
    [InlineData("失效 早退5分钟｜人脸识别", WeComPunchMark.Invalid)]
    [InlineData("失效", WeComPunchMark.Invalid)]
    [InlineData("正常(管理员校准)", WeComPunchMark.Calibrated)]
    [InlineData("正常(补卡)", WeComPunchMark.None)]
    [InlineData("正常｜人脸识别", WeComPunchMark.None)]
    [InlineData(null, WeComPunchMark.None)]
    public void Mark_Comes_From_The_WeCom_Status_Column(string? status, WeComPunchMark expected)
        => WeComPunchStatus.MarkOf(status).ShouldBe(expected);
}
