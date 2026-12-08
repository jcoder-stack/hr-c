using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Punch;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Correction;

public class CorrectionRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly ICorrectionRepository _repository;
    private readonly Guid _employeeId = Guid.NewGuid();

    public CorrectionRepository_Tests() => _repository = GetRequiredService<ICorrectionRepository>();

    private Task<AttendanceCorrection> InsertAsync(CorrectionPayload payload, DateOnly from, DateOnly to, Action<AttendanceCorrection>? tweak = null)
        => WithUnitOfWorkAsync(async () =>
        {
            var correction = new AttendanceCorrection(Guid.NewGuid(), null, _employeeId, from, to, payload, "设备故障漏打卡");
            tweak?.Invoke(correction);
            return await _repository.InsertAsync(correction);
        });

    [Fact]
    public async Task Attachments_Survive_A_Round_Trip()
    {
        var saved = await InsertAsync(new AddPunchPayload(new DateTime(2026, 8, 5, 1, 0, 0, DateTimeKind.Utc), PunchKind.Normal), new DateOnly(2026, 8, 5), new DateOnly(2026, 8, 5),
            c => c.AddAttachment(Guid.NewGuid(), "判责书.pdf", "application/pdf", 2048, "abc123", "blob/1"));

        var loaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(saved.Id));
        var attachment = loaded.Attachments.ShouldHaveSingleItem();
        attachment.FileName.ShouldBe("判责书.pdf");
        attachment.Sha256.ShouldBe("abc123");
        attachment.CorrectionId.ShouldBe(saved.Id);
        ((AddPunchPayload)loaded.ReadPayload()).PunchAtUtc.ShouldBe(new DateTime(2026, 8, 5, 1, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Calculation_Effects_Return_Active_ExcuseDay_VoidPunch_And_AddPunch_But_Not_Confirm()
    {
        var aug = new DateOnly(2026, 8, 10);
        await InsertAsync(new ConfirmPayload(AttendanceIssueFlags.Late, 12, 0, 0), aug, aug);
        await InsertAsync(new ExcuseDayPayload(AttendanceIssueFlags.Late), aug, aug);
        await InsertAsync(new VoidPunchPayload(Guid.NewGuid(), "u001|2026-08-10 08:01", new DateTime(2026, 8, 10, 0, 1, 0, DateTimeKind.Utc)), aug, aug);
        await InsertAsync(new AddPunchPayload(new DateTime(2026, 8, 10, 1, 0, 0, DateTimeKind.Utc), PunchKind.Normal), aug, aug);
        var revoked = await InsertAsync(new ExcuseDayPayload(AttendanceIssueFlags.Absent), aug, aug);
        await WithUnitOfWorkAsync(async () =>
        {
            var target = await _repository.GetAsync(revoked.Id);
            target.Revoke(null, "判定有误重新复核", new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc));
            await _repository.UpdateAsync(target);
        });

        var excusals = await WithUnitOfWorkAsync(() => _repository.GetCalculationEffectsAsync(new[] { _employeeId }, aug, aug));

        excusals.Select(x => x.Kind).OrderBy(x => x).ShouldBe(new[] { CorrectionKind.AddPunch, CorrectionKind.VoidPunch, CorrectionKind.ExcuseDay }.OrderBy(x => x));
    }
}
