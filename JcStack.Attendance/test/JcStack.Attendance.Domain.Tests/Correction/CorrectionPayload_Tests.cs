using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction;

public class CorrectionPayload_Tests
{
    // 有序 Guid 的前 12 位是毫秒时间戳：同一毫秒建的两条纠正，派生记录的外部编号不能相同，否则撞唯一索引
    [Fact]
    public void Corrections_Created_In_The_Same_Millisecond_Get_Different_External_Record_Ids()
        => CorrectionDerivation.ExternalRecordId(new Guid("3a24ac8f-beed-beb7-21cb-38371fd56f3e"))
            .ShouldNotBe(CorrectionDerivation.ExternalRecordId(new Guid("3a24ac8f-beed-0000-0000-000000000001")));

    [Fact]
    public void AddPunch_Counts_As_Makeup_Unless_Explicitly_Unchecked()
    {
        var legacyJson = "{\"PunchAtUtc\":\"2026-08-05T01:00:00Z\",\"Kind\":0}";
        ((AddPunchPayload)CorrectionPayloads.Deserialize(CorrectionKind.AddPunch, legacyJson)).CountAsMakeup.ShouldBeTrue();

        var optedOut = new AddPunchPayload(new DateTime(2026, 8, 5, 1, 0, 0, DateTimeKind.Utc), PunchKind.Normal, CountAsMakeup: false);
        ((AddPunchPayload)CorrectionPayloads.Deserialize(CorrectionKind.AddPunch, CorrectionPayloads.Serialize(optedOut))).CountAsMakeup.ShouldBeFalse();
    }

    [Fact]
    public void AddPunch_Without_Side_Does_Not_Take_Part_In_Shift_Matching()
    {
        var legacyJson = "{\"PunchAtUtc\":\"2026-08-05T01:00:00Z\",\"Kind\":0,\"CountAsMakeup\":true}";
        ((AddPunchPayload)CorrectionPayloads.Deserialize(CorrectionKind.AddPunch, legacyJson)).Side.ShouldBeNull();

        var checkIn = new AddPunchPayload(new DateTime(2026, 8, 5, 1, 0, 0, DateTimeKind.Utc), PunchKind.Normal, Side: PunchType.CheckIn);
        ((AddPunchPayload)CorrectionPayloads.Deserialize(CorrectionKind.AddPunch, CorrectionPayloads.Serialize(checkIn))).Side.ShouldBe(PunchType.CheckIn);
    }

    [Fact]
    public void ConfirmPayload_Describe()
    {
        ConfirmPayload.Describe(AttendanceIssueFlags.Late | AttendanceIssueFlags.MissingCheckOut, 12, 0, 0).ShouldBe("迟到 12 分钟、缺下班卡");
        ConfirmPayload.Describe(AttendanceIssueFlags.None, 0, 0, 0).ShouldBe("无异常");
    }

    [Fact]
    public void ConfirmPayload_Matches_Compares_Flags_And_Minutes()
    {
        var figures = DayFigures.Empty with { IssueFlags = AttendanceIssueFlags.Late, LateMinutes = 12 };
        var payload = ConfirmPayload.From(figures);
        payload.Matches(figures).ShouldBeTrue();
        payload.Matches(figures with { LateMinutes = 13 }).ShouldBeFalse();
        payload.Matches(figures with { IssueFlags = AttendanceIssueFlags.Late | AttendanceIssueFlags.EarlyLeave }).ShouldBeFalse();
    }
}
