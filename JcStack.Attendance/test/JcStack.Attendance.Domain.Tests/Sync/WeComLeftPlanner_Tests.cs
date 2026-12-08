using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComLeftPlanner_Tests
{
    private static DateOnly Nov(int day) => new(2026, 11, day);
    private static Employee Person(string? account = "a", DateOnly? hire = null)
    {
        var e = new Employee(Guid.NewGuid(), null, "甲").CorrectHireDate(hire);
        if (account != null) e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        return e;
    }

    [Fact]
    public void Only_bound_people_without_any_returned_row_are_probed()
    {
        var silent = Person("silent");
        var left = Person("left").Terminate(Nov(3));
        var alreadyGone = Person("gone").TerminateByWeCom(Nov(5), Nov(6));
        var people = new[] { silent, left, alreadyGone, Person("returned"), Person(null) };

        WeComLeftPlanner.ToProbe(people, new HashSet<string> { "returned" }).ShouldBe(new[] { silent, left });
    }

    [Fact]
    public void Only_active_people_whose_account_is_gone_are_marked()
    {
        var gone = Person("gone");
        var reinstated = Person("reinstated").TerminateByWeCom(Nov(5), Nov(6)).ReopenEmployment();
        var people = new[] { gone, Person("answers"), Person(null), Person("left").Terminate(Nov(3)), Person("future", hire: Nov(25)), reinstated };

        WeComLeftPlanner.ToMark(people, new HashSet<string> { "gone", "left", "future", "reinstated" }, Nov(20)).ShouldBe(new[] { gone });
    }

    [Fact]
    public void Account_back_in_wecom_undoes_only_an_inferred_leave()
    {
        var inferred = Person().TerminateByWeCom(Nov(5), Nov(6));
        var confirmed = Person().TerminateByWeCom(Nov(5), Nov(6)).Terminate(Nov(7));

        inferred.SeenInWeCom().ShouldBeTrue();
        inferred.IsActiveOn(Nov(20)).ShouldBeTrue();
        confirmed.SeenInWeCom().ShouldBeFalse();
        confirmed.LeaveDate.ShouldBe(Nov(7));
    }
}
