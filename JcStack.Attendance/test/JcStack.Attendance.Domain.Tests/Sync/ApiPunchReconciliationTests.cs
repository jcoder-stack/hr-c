using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class ApiPunchReconciliationTests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
    private static IReadOnlySet<DateOnly> Observed(params string[] days) => days.Select(DateOnly.Parse).ToHashSet();
    private static readonly Guid Employee = Guid.NewGuid();

    private static ApiSyncedPunch Card(string local, Guid? id = null, string key = "k")
        => new(id ?? Guid.NewGuid(), Employee, key, TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(DateTime.Parse(local), DateTimeKind.Unspecified), Tz));

    private static ApiPunchReconciliation Plan(ApiSyncedPunch card, bool inApi = false, bool hasReports = true, Guid[]? voidedIds = null, string[]? voidedKeys = null, ClosedRange[]? closed = null, string[]? observed = null)
        => ApiPunchReconciliation.Plan(new[] { card },
            inApi ? new HashSet<(Guid, DateTime)> { (card.EmployeeId, card.PunchTimeUtc) } : new HashSet<(Guid, DateTime)>(),
            hasReports ? new HashSet<Guid> { card.EmployeeId } : new HashSet<Guid>(),
            new HashSet<Guid>(voidedIds ?? Array.Empty<Guid>()), new HashSet<string>(voidedKeys ?? Array.Empty<string>()),
            closed ?? Array.Empty<ClosedRange>(), Observed(observed ?? new[] { "2026-10-31", "2026-11-01" }), Tz);

    [Fact]
    public void Card_The_Api_No_Longer_Returns_Is_Removed()
        => Plan(Card("2026-10-31 08:48")).Removable.Count.ShouldBe(1);

    [Fact]
    public void Card_The_Api_Still_Returns_Stays()
        => Plan(Card("2026-10-31 08:48"), inApi: true).Removable.ShouldBeEmpty();

    [Fact]
    public void Card_Of_A_Day_No_Report_Has_Been_Seen_For_Is_Not_Judged()
        => Plan(Card("2026-11-05 08:48"), observed: new[] { "2026-11-04" }).Removable.ShouldBeEmpty();

    [Fact]
    public void Person_Without_Any_Report_Keeps_The_Card_And_Is_Reported()
    {
        var plan = Plan(Card("2026-10-31 08:48"), hasReports: false);

        plan.Removable.ShouldBeEmpty();
        plan.NoReportEmployees.ShouldBe(new[] { Employee });
    }

    [Fact]
    public void Voided_Card_Stays_Whether_Matched_By_Id_Or_Key()
    {
        var id = Guid.NewGuid();
        Plan(Card("2026-10-31 08:48", id), voidedIds: new[] { id }).Removable.ShouldBeEmpty();
        Plan(Card("2026-10-31 08:48", key: "u|t"), voidedKeys: new[] { "u|t" }).Removable.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("2026-10-31 08:48")]
    [InlineData("2026-11-01 08:00")]
    public void Closed_Period_And_Its_Last_Night_Tail_Are_Left_Alone(string local)
    {
        var closed = new[] { new ClosedRange(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), "2026-10", null) };

        Plan(Card(local), closed: closed).Removable.ShouldBeEmpty();
    }
}
