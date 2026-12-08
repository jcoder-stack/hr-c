using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class EmployeePeriodSummary_Tests
{
    private static SummaryResult Filled() => new(
        new SummaryFigures(22, 22, 1, 10560, 0, 0m, 480, 1m, 0, 0m, 0, 0m, 21m, 1, 20, 0, 0, 0, 0, 0, 2, 0, 0, 0m, 0, 0, 0, 0, 0m, 0m),
        new[] { new LeaveTypeMinutes(LeaveType.Personal, 480, 1m) });

    [Fact] public void Manual_Row_Is_Zeroed_And_Reports_Change_Only_When_Something_Changed()
    {
        var row = new EmployeePeriodSummary(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        row.Apply(Filled());
        // 系统行改成人工行：数字清零、假别清空，两步都报「变了」
        (row.Apply(SummaryResult.Empty) | row.SetSettlementMode(SettlementMode.Manual)).ShouldBeTrue();
        row.SettlementMode.ShouldBe(SettlementMode.Manual); row.Figures.ScheduledDays.ShouldBe(0); row.Figures.LateMinutes.ShouldBe(0); row.LeaveByType.ShouldBeEmpty();
        // 再标一次人工：什么都没变
        (row.Apply(SummaryResult.Empty) | row.SetSettlementMode(SettlementMode.Manual)).ShouldBeFalse();
    }

    [Fact] public void Switching_Back_To_System_Restores_The_Numbers()
    {
        var row = new EmployeePeriodSummary(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        row.Apply(SummaryResult.Empty); row.SetSettlementMode(SettlementMode.Manual);
        (row.Apply(Filled()) | row.SetSettlementMode(SettlementMode.System)).ShouldBeTrue();
        row.SettlementMode.ShouldBe(SettlementMode.System); row.Figures.ScheduledDays.ShouldBe(22); row.Figures.LateMinutes.ShouldBe(20); row.LeaveByType.Count.ShouldBe(1);
    }

    [Fact] public void Reapplying_The_Same_Result_Is_Not_A_Change_But_One_Differing_Figure_Is()
    {
        var row = new EmployeePeriodSummary(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        row.Apply(Filled()).ShouldBeTrue();
        row.Apply(Filled()).ShouldBeFalse();

        var bumped = Filled() with { Figures = Filled().Figures with { OvertimeMinutes = 30 } };
        row.Apply(bumped).ShouldBeTrue();
        row.Figures.ShouldBe(bumped.Figures);
    }

    // 从库里加载的按假别明细没有固定顺序，同样的明细换个顺序不能算变化
    [Fact] public void Same_Leave_Types_In_Another_Order_Is_Not_A_Change()
    {
        var personal = new LeaveTypeMinutes(LeaveType.Personal, 480, 1m);
        var sick = new LeaveTypeMinutes(LeaveType.Sick, 240, 0.5m);
        var row = new EmployeePeriodSummary(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        row.Apply(Filled() with { LeaveByType = new[] { personal, sick } }).ShouldBeTrue();

        row.Apply(Filled() with { LeaveByType = new[] { sick, personal } }).ShouldBeFalse();
        row.Apply(Filled() with { LeaveByType = new[] { sick } }).ShouldBeTrue();
    }
}
