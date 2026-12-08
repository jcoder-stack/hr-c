using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComSyncResultGroups_Tests
{
    private static SyncRunItem Item(SyncRunItemType type, string message = "m", string? account = null, Guid? employeeId = null)
        => new(Guid.NewGuid(), null, Guid.NewGuid(), new SyncRunItemDraft(type, null, null, account, message, employeeId));

    [Fact]
    public void To_handle_groups_follow_the_order_HR_works_through_them()
    {
        var shuffled = new[]
        {
            SyncRunItemType.PunchDayNotInReport, SyncRunItemType.MemberListSuspicious, SyncRunItemType.OtherPeriodNeedsRecalculation,
            SyncRunItemType.RecalculationSkipped, SyncRunItemType.ApprovalNotFound, SyncRunItemType.UnrecognizedApproval,
            SyncRunItemType.MemberDeleted, SyncRunItemType.InferredLeaveChanged, SyncRunItemType.AccountNotMatched, SyncRunItemType.NeedsFileUpload
        }.Select(t => Item(t)).ToList();

        var (toHandle, _) = WeComSyncResultGroups.Of(shuffled);

        toHandle.Select(g => g.Type).ShouldBe(new[]
        {
            SyncRunItemType.NeedsFileUpload, SyncRunItemType.AccountNotMatched, SyncRunItemType.InferredLeaveChanged, SyncRunItemType.MemberDeleted,
            SyncRunItemType.UnrecognizedApproval, SyncRunItemType.ApprovalNotFound, SyncRunItemType.RecalculationSkipped,
            SyncRunItemType.OtherPeriodNeedsRecalculation, SyncRunItemType.MemberListSuspicious, SyncRunItemType.PunchDayNotInReport
        });
    }

    [Fact]
    public void Types_HR_does_not_have_to_handle_go_to_informational_removed_cards_first()
    {
        var items = new[] { SyncRunItemType.Created, SyncRunItemType.AccountCreated, SyncRunItemType.ApiPunchRemoved, SyncRunItemType.Linked }
            .Select(t => Item(t)).ToList();

        var (toHandle, informational) = WeComSyncResultGroups.Of(items);

        toHandle.ShouldBeEmpty();
        informational.Select(g => g.Type).ShouldBe(new[]
        {
            SyncRunItemType.ApiPunchRemoved, SyncRunItemType.Linked, SyncRunItemType.Created, SyncRunItemType.AccountCreated
        });
    }

    [Fact]
    public void Items_keep_their_order_and_identity_inside_a_group_and_empty_groups_are_absent()
    {
        var emp = Guid.NewGuid();
        var items = new List<SyncRunItem>
        {
            Item(SyncRunItemType.AccountNotMatched, "first", "A1"),
            Item(SyncRunItemType.NeedsFileUpload, "x", "B1", emp),
            Item(SyncRunItemType.AccountNotMatched, "second", "A2")
        };

        var (toHandle, informational) = WeComSyncResultGroups.Of(items);

        informational.ShouldBeEmpty();
        toHandle.Count.ShouldBe(2);
        toHandle[0].Items.ShouldHaveSingleItem().ShouldSatisfyAllConditions(i => i.EmployeeId.ShouldBe(emp), i => i.Account.ShouldBe("B1"));
        toHandle[1].Items.Select(i => i.Message).ShouldBe(new[] { "first", "second" });
    }

    [Fact]
    public void Empty_input_gives_two_empty_lists()
    {
        var (toHandle, informational) = WeComSyncResultGroups.Of(Array.Empty<SyncRunItem>());

        toHandle.ShouldBeEmpty();
        informational.ShouldBeEmpty();
    }
}
