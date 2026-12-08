using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleHorizonPlanner_Tests
{
    private static readonly DateOnly Today = new(2026, 9, 9);
    private static readonly Guid A = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid B = new("bbbbbbbb-0000-0000-0000-000000000002");

    private static EmployeeScheduleWindow Window(Guid id, DateOnly from, DateOnly to) => new(id, from, to);
    private static EmployeeScheduleCoverage Contiguous(Guid id, DateOnly first, DateOnly last)
        => new(id, first, last, last.DayNumber - first.DayNumber + 1);

    /// <summary>今天 2026-09-09，地平线 3 个月后（第 91 天）；偏移都按天数。覆盖首日为空表示一行都没有，行数为 0 表示首末之间连续。</summary>
    [Theory]
    [InlineData(0, 91, 0, 91, 0, null)]       // 连续覆盖到地平线
    [InlineData(0, 91, null, null, 0, 0)]     // 一行都没有：从窗口起点起
    [InlineData(0, 91, 0, 91, 10, 0)]         // 末日已到地平线，只看 MAX 会判「已覆盖」；行数对不上首末跨度才暴露中间的洞
    [InlineData(0, 91, 87, 91, 0, 0)]         // 只有地平线末端几天有行，前面整段是空的
    [InlineData(0, 91, 0, 30, 0, 31)]         // 只缺尾巴：从末行次日起
    [InlineData(10, 91, 0, 91, 0, 0)]         // 窗口之前留着不该存在的排班行（分配起效日被改晚）：从首行重排才清得掉
    [InlineData(10, 91, 0, 86, 0, 0)]         // 前有多余行、后有缺口：取更早的一格，一次重排一起收掉
    [InlineData(30, 91, 30, 91, 0, null)]     // 分配下月才生效：本月没有行是合法的
    [InlineData(0, 30, 0, 30, 0, null)]       // 分配月中到期：到期之后没有行是合法的
    [InlineData(0, 30, 0, 10, 0, 11)]         // 窗口终点早于地平线，缺口终点仍取地平线，交给生成器清理窗口之外的部分
    [InlineData(0, 30, 0, 61, 0, 31)]         // 窗口收窄后留下的多余行：从窗口终点次日起，而不是覆盖末日次日
    public void A_Gap_Starts_Where_The_Rows_Stop_Matching_The_Employees_Window(int windowFrom, int windowTo, int? coverageFirst, int? coverageLast, int rowCount, int? gapFrom)
    {
        var horizonEnd = Today.AddMonths(3);
        var coverage = coverageFirst is { } first
            ? new[] { new EmployeeScheduleCoverage(A, Today.AddDays(first), Today.AddDays(coverageLast!.Value), rowCount > 0 ? rowCount : coverageLast.Value - first + 1) }
            : Array.Empty<EmployeeScheduleCoverage>();

        var gaps = ScheduleHorizonPlanner.FindGaps(horizonEnd, new[] { Window(A, Today.AddDays(windowFrom), Today.AddDays(windowTo)) }, coverage);

        if (gapFrom is null) { gaps.ShouldBeEmpty(); return; }
        var gap = gaps.ShouldHaveSingleItem();
        (gap.From, gap.To).ShouldBe((Today.AddDays(gapFrom.Value), horizonEnd));
        gap.EmployeeIds.ShouldBe(new[] { A });
    }

    [Fact]
    public void Employees_With_The_Same_Gap_Start_Land_In_One_Group()
    {
        var horizonEnd = Today.AddMonths(3);
        var last = horizonEnd.AddDays(-1);

        var gaps = ScheduleHorizonPlanner.FindGaps(horizonEnd,
            new[] { Window(A, Today, horizonEnd), Window(B, Today, horizonEnd) },
            new[] { Contiguous(A, Today, last), Contiguous(B, Today, last) });

        var gap = gaps.ShouldHaveSingleItem();
        gap.From.ShouldBe(horizonEnd);
        gap.To.ShouldBe(horizonEnd);
        gap.EmployeeIds.ShouldBe(new[] { A, B }, ignoreOrder: true);
    }

    [Fact]
    public void An_Employee_Behind_The_Others_Gets_Their_Own_Group()
    {
        // 一个人的洞从更早开始，不该把其余人拖进这段大区间陪跑
        var horizonEnd = Today.AddMonths(3);
        var behind = new EmployeeScheduleCoverage(A, Today, horizonEnd, 10);

        var gaps = ScheduleHorizonPlanner.FindGaps(horizonEnd,
            new[] { Window(A, Today, horizonEnd), Window(B, Today, horizonEnd) },
            new[] { behind, Contiguous(B, Today, horizonEnd.AddDays(-1)) });

        gaps.Count.ShouldBe(2);
        gaps.Single(g => g.EmployeeIds.Contains(A)).From.ShouldBe(Today);
        gaps.Single(g => g.EmployeeIds.Contains(B)).From.ShouldBe(horizonEnd);
    }

    [Fact]
    public void Too_Many_Distinct_Gap_Starts_Collapse_Into_One_Group()
    {
        // 分组数无上限时一次会入队几百个作业；超过上限就退回单组，起点取全体最早
        var horizonEnd = Today.AddMonths(3);
        var windows = new List<EmployeeScheduleWindow>();
        var coverage = new List<EmployeeScheduleCoverage>();
        for (var i = 0; i <= 10; i++)
        {
            var id = Guid.NewGuid();
            windows.Add(Window(id, Today, horizonEnd));
            coverage.Add(Contiguous(id, Today, Today.AddDays(i)));
        }

        var gaps = ScheduleHorizonPlanner.FindGaps(horizonEnd, windows, coverage);

        var gap = gaps.ShouldHaveSingleItem();
        gap.From.ShouldBe(Today.AddDays(1));
        gap.EmployeeIds.Count.ShouldBe(11);
    }
}
