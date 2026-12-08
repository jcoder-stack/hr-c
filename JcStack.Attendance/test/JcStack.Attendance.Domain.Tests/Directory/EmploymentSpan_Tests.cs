using System;
using System.Collections.Generic;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class EmploymentSpan_Tests
{
    private static DateOnly D(int m, int d) => new(2026, m, d);

    public static IEnumerable<object?[]> FirstDifferenceCases()
    {
        // 返聘：新段入职日
        yield return new object?[] { new[] { new EmploymentSpan(D(1, 1), D(9, 5)) }, new[] { new EmploymentSpan(D(1, 1), D(9, 5)), new EmploymentSpan(D(9, 15), null) }, D(9, 15) };
        // 同月离职又返聘：空档首日
        yield return new object?[] { new[] { new EmploymentSpan(D(1, 1), null) }, new[] { new EmploymentSpan(D(1, 1), D(9, 5)), new EmploymentSpan(D(9, 15), null) }, D(9, 6) };
        // 覆盖相同
        yield return new object?[] { new[] { new EmploymentSpan(D(1, 1), D(9, 5)) }, new[] { new EmploymentSpan(D(1, 1), D(9, 5)) }, null };
        // 补上未知的入职日期：从最早一天起就不同
        yield return new object?[] { new[] { new EmploymentSpan(null, null) }, new[] { new EmploymentSpan(D(3, 1), null) }, DateOnly.MinValue };
    }

    [Theory]
    [MemberData(nameof(FirstDifferenceCases))]
    public void First_Difference_Is_The_First_Day_Whose_Coverage_Changed(EmploymentSpan[] before, EmploymentSpan[] after, DateOnly? expected)
        => EmploymentSpan.FirstDifference(before, after).ShouldBe(expected);
}
