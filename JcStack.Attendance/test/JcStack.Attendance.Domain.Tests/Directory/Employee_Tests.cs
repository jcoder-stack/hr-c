using System;
using JcStack.Attendance.Directory;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Directory;

public class Employee_Tests
{
    private static Employee New() => new(Guid.NewGuid(), null, "张三");

    // 空串会占住唯一索引，第二个没填工号的员工就存不进去
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_Blank_Employee_No_Means_None(string blank)
        => New().SetEmployeeNo(blank).EmployeeNo.ShouldBeNull();

    // 离职后回来打卡（办手续、领东西）不是没排班：人已不在职，不给他排班
    [Theory]
    [InlineData("2026-09-05", false)]   // 离职当天
    [InlineData("2026-09-06", true)]    // 离职后、再入职前
    [InlineData("2026-09-15", false)]   // 再入职当天
    [InlineData("2026-12-31", false)]   // 再入职后仍在职
    [InlineData("2025-12-31", false)]   // 首次入职前不算离职
    public void Has_Left_By_Only_After_A_Leave_Date_Outside_Every_Span(string date, bool expected)
        => New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 9, 5)).Rehire(new DateOnly(2026, 9, 15))
            .HasLeftBy(DateOnly.Parse(date)).ShouldBe(expected);

    [Fact]
    public void Employment_Runs_From_The_Hire_Date_To_The_Leave_Date()
    {
        var e = New();
        e.CorrectHireDate(new DateOnly(2026, 8, 24));
        e.IsActiveOn(new DateOnly(2026, 8, 23)).ShouldBeFalse();   // 入职前
        e.IsActiveOn(new DateOnly(2026, 8, 24)).ShouldBeTrue();    // 入职当天
        e.IsActiveOn(new DateOnly(2026, 9, 30)).ShouldBeTrue();

        e.Terminate(new DateOnly(2026, 8, 27));
        e.IsActiveOn(new DateOnly(2026, 8, 27)).ShouldBeTrue();    // 离职当天
        e.IsActiveOn(new DateOnly(2026, 8, 28)).ShouldBeFalse();   // 离职后
    }

    [Fact]
    public void A_Leave_Date_Before_The_Hire_Date_Would_Leave_Nobody_Employed_On_Any_Day()
        => Should.Throw<BusinessException>(() => New().CorrectHireDate(new DateOnly(2026, 8, 27)).Terminate(new DateOnly(2026, 8, 24)))
            .Code.ShouldBe(AttendanceErrorCodes.EmployeeDatesInvalid);

    private static readonly DateOnly Jan1 = new(2026, 1, 1);

    [Fact]
    public void Rehire_Keeps_The_Earlier_Span_And_Leaves_A_Gap()
    {
        var e = New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 9, 5)).Rehire(new DateOnly(2026, 9, 15));

        e.Employments.Count.ShouldBe(2);
        e.IsActiveOn(new DateOnly(2026, 9, 5)).ShouldBeTrue();
        e.IsActiveOn(new DateOnly(2026, 9, 6)).ShouldBeFalse();
        e.IsActiveOn(new DateOnly(2026, 9, 14)).ShouldBeFalse();
        e.IsActiveOn(new DateOnly(2026, 9, 15)).ShouldBeTrue();
        e.HireDate.ShouldBe(new DateOnly(2026, 9, 15));
        e.LeaveDate.ShouldBeNull();
        e.Status.ShouldBe(EmployeeStatus.Active);
        e.FirstHireDate.ShouldBe(Jan1);
        e.HireDates.ShouldBe(new[] { Jan1, new DateOnly(2026, 9, 15) });
    }

    [Fact]
    public void Rehire_Needs_A_Leaver_And_A_Date_After_The_Leave_Date()
    {
        Should.Throw<BusinessException>(() => New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 9, 5)).Rehire(new DateOnly(2026, 9, 5)))
            .Code.ShouldBe(AttendanceErrorCodes.EmployeeRehireDateNotAfterLeave);
        Should.Throw<BusinessException>(() => New().CorrectHireDate(Jan1).Rehire(new DateOnly(2026, 9, 15)))
            .Code.ShouldBe(AttendanceErrorCodes.EmployeeNotLeft);
    }

    [Theory]
    [InlineData("2026-09-05")]
    [InlineData(null)]
    public void Correcting_The_Current_Hire_Date_Into_The_Previous_Span_Or_To_Unknown_Is_Rejected(string? hire)
    {
        var e = New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 9, 5)).Rehire(new DateOnly(2026, 9, 15));

        Should.Throw<BusinessException>(() => e.CorrectHireDate(hire == null ? null : DateOnly.Parse(hire))).Code.ShouldBe(AttendanceErrorCodes.EmploymentSpansOverlap);
        e.HireDate.ShouldBe(new DateOnly(2026, 9, 15));
    }

    [Fact]
    public void Terminate_On_An_Ended_Span_Corrects_Its_Leave_Date()
    {
        var e = New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 9, 5));

        e.Terminate(new DateOnly(2026, 9, 8));

        e.Employments.ShouldHaveSingleItem().LeaveDate.ShouldBe(new DateOnly(2026, 9, 8));
    }

    [Fact]
    public void Reopen_Clears_The_Current_Leave_Date_Of_A_Leaver_Only()
    {
        var e = New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 7, 31));

        e.ReopenEmployment();

        e.Status.ShouldBe(EmployeeStatus.Active);
        e.LeaveDate.ShouldBeNull();
        e.IsActiveOn(new DateOnly(2026, 9, 1)).ShouldBeTrue();
        Should.Throw<BusinessException>(() => e.ReopenEmployment()).Code.ShouldBe(AttendanceErrorCodes.EmploymentNotEnded);
    }

    [Fact]
    public void Earlier_Span_Is_Added_Before_The_First_Unless_It_Reaches_It()
    {
        var e = New().CorrectHireDate(new DateOnly(2026, 6, 1));

        Should.Throw<BusinessException>(() => e.AddEarlierSpan(new DateOnly(2025, 1, 1), new DateOnly(2026, 6, 1)))
            .Code.ShouldBe(AttendanceErrorCodes.EmploymentSpansOverlap);
        e.AddEarlierSpan(new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31));

        e.Employments.Count.ShouldBe(2);
        e.FirstHireDate.ShouldBe(new DateOnly(2025, 1, 1));
        e.HireDate.ShouldBe(new DateOnly(2026, 6, 1));
        e.IsActiveOn(new DateOnly(2026, 3, 1)).ShouldBeFalse();
    }

    [Fact]
    public void Employed_During_Looks_At_Every_Span()
    {
        var e = New().CorrectHireDate(Jan1).Terminate(new DateOnly(2026, 3, 31)).Rehire(new DateOnly(2026, 9, 1));

        e.IsEmployedDuring(new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 30)).ShouldBeTrue();
        e.IsEmployedDuring(new DateOnly(2026, 4, 1), new DateOnly(2026, 8, 31)).ShouldBeFalse();
        e.IsEmployedDuring(new DateOnly(2026, 8, 31), new DateOnly(2026, 9, 1)).ShouldBeTrue();
    }

    [Fact]
    public void SetDepartments_Keeps_Order_And_Drops_Duplicates()
    {
        var e = new Employee(Guid.NewGuid(), null, "u");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();

        e.SetDepartments(new[] { (b, "B"), (a, "A"), (b, "B") }, Guid.NewGuid);

        e.DepartmentIdsInOrder().ShouldBe(new[] { b, a });

        e.SetDepartments(Array.Empty<(Guid, string)>(), Guid.NewGuid);
        e.DepartmentIdsInOrder().ShouldBeEmpty();
    }
}
