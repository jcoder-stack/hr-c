using System;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class PendingRowCodec_Tests
{
    private static readonly ApprovalHead Head = new(3, "202608010001", "u9", "员工九", WeComApprovalStatus.Approved,
        new DateTime(2026, 8, 1, 9, 0, 0), new DateTime(2026, 8, 1, 10, 30, 0), "事由", null, "同意");

    [Fact]
    public void Punch_Rows_With_And_Without_A_Time_Round_Trip()
    {
        var timed = new PunchRow(2, "u9", "员工九", "公司/组A", "考勤组1", "下班打卡", new DateOnly(2026, 8, 3), new TimeSpan(18, 5, 0), true, "正常", "请假");
        var payload = PendingRowCodec.Encode(timed);
        PendingRowCodec.IsSnapshot(payload).ShouldBeFalse();
        PendingRowCodec.DecodePunch(payload).ShouldBe(timed);

        var untimed = new PunchRow(2, "u9", "员工九", null, null, "上班打卡", new DateOnly(2026, 8, 3), null, false, "未打卡");
        PendingRowCodec.DecodePunch(PendingRowCodec.Encode(untimed)).ShouldBe(untimed);
    }

    [Fact]
    public void Snapshot_Round_Trips_And_Is_Told_Apart_From_Rows()
    {
        var snapshot = new PunchSnapshotRow("u9", new DateOnly(2026, 8, 3), "考勤组1", "09:00-18:00");

        var payload = PendingRowCodec.Encode(snapshot);

        PendingRowCodec.IsSnapshot(payload).ShouldBeTrue();
        PendingRowCodec.DecodeSnapshot(payload).ShouldBe(snapshot);
        Should.Throw<InvalidOperationException>(() => PendingRowCodec.DecodePunch(payload));
    }

    [Fact]
    public void Approval_Rows_Round_Trip()
    {
        var leave = new LeaveRow(Head, "假期", "事假", RequestGranularity.HalfDay, new DateOnly(2026, 8, 3), new DateOnly(2026, 8, 4),
            DayPart.Afternoon, DayPart.Morning, null, null, "1天", 1m, DurationUnit.Days);
        PendingRowCodec.DecodeApproval<LeaveRow>(PendingRowCodec.Encode(leave)).ShouldBe(leave);

        var outing = new OutingRow(Head, new DateTime(2026, 8, 3, 9, 0, 0), new DateTime(2026, 8, 3, 11, 30, 0), "客户处", "2.5小时", 2.5m, DurationUnit.Hours);
        PendingRowCodec.DecodeApproval<OutingRow>(PendingRowCodec.Encode(outing)).ShouldBe(outing);

        var trip = new BusinessTripRow(Head, new DateOnly(2026, 8, 3), DayPart.Morning, new DateOnly(2026, 8, 5), DayPart.Afternoon, "外地", "3天", 3m, DurationUnit.Days);
        PendingRowCodec.DecodeApproval<BusinessTripRow>(PendingRowCodec.Encode(trip)).ShouldBe(trip);

        var makeup = new MakeupRow(Head, new DateOnly(2026, 8, 3), PunchType.CheckIn, "09:00-18:00", new DateTime(2026, 8, 3, 9, 0, 0));
        PendingRowCodec.DecodeApproval<MakeupRow>(PendingRowCodec.Encode(makeup)).ShouldBe(makeup);
    }
}
