using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Correction;

public class AttendanceCorrection_Tests
{
    private static readonly DateOnly Day = new(2026, 8, 5);

    private static AttendanceCorrection New(CorrectionPayload? payload = null, string reason = "设备故障漏打卡")
        => new(Guid.NewGuid(), null, Guid.NewGuid(), Day, Day,
            payload ?? new AddPunchPayload(new DateTime(2026, 8, 5, 1, 0, 0, DateTimeKind.Utc), PunchKind.Normal), reason);

    [Fact]
    public void Reason_Shorter_Than_The_Minimum_Is_Rejected()
        => Should.Throw<BusinessException>(() => New(reason: "漏打卡")).Code.ShouldBe(AttendanceErrorCodes.CorrectionReasonTooShort);

    [Fact]
    public void Revoking_Twice_Is_Rejected()
    {
        var correction = New();
        correction.Revoke(Guid.NewGuid(), "判责书认定非本人责任", new DateTime(2026, 8, 6, 2, 0, 0, DateTimeKind.Utc));

        correction.Status.ShouldBe(CorrectionStatus.Revoked);
        Should.Throw<BusinessException>(() => correction.Revoke(Guid.NewGuid(), "再作废一次", DateTime.UtcNow))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionAlreadyRevoked);
    }

    [Fact]
    public void Attachments_Are_Capped_And_Type_Checked()
    {
        var correction = New();
        for (var i = 0; i < AttendanceConsts.MaxCorrectionAttachments; i++)
            correction.AddAttachment(Guid.NewGuid(), $"证明{i}.png", "image/png", 1024, "hash", $"blob/{i}");

        correction.Attachments.Count.ShouldBe(AttendanceConsts.MaxCorrectionAttachments);
        Should.Throw<BusinessException>(() => correction.AddAttachment(Guid.NewGuid(), "多的.png", "image/png", 1024, "hash", "blob/x"))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionAttachmentInvalid);

        var another = New();
        Should.Throw<BusinessException>(() => another.AddAttachment(Guid.NewGuid(), "脚本.exe", "application/x-msdownload", 1024, "hash", "blob/y"))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionAttachmentInvalid);
        Should.Throw<BusinessException>(() => another.AddAttachment(Guid.NewGuid(), "大图.png", "image/png", AttendanceConsts.MaxCorrectionAttachmentBytes + 1, "hash", "blob/z"))
            .Code.ShouldBe(AttendanceErrorCodes.CorrectionAttachmentInvalid);
    }
}
