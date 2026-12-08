using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Correction;

public class CorrectionManager_Tests : CorrectionTestBase
{
    private static readonly Guid Employee = AttendanceTestData.EmployeeAId;
    private static readonly DateOnly Workday = new(2025, 12, 3);

    private readonly CorrectionManager _manager;
    private readonly ICorrectionRepository _corrections;
    private readonly IPunchRecordRepository _punches;

    public CorrectionManager_Tests()
    {
        _manager = GetRequiredService<CorrectionManager>();
        _corrections = GetRequiredService<ICorrectionRepository>();
        _punches = GetRequiredService<IPunchRecordRepository>();
    }

    private Task<AttendanceCorrection> CreateAsync(CorrectionPayload payload, DateOnly? from = null, DateOnly? to = null, params CorrectionAttachmentSource[] attachments)
        => WithUnitOfWorkAsync(() => _manager.CreateAsync(new CorrectionDraft(Employee, from ?? Workday, to ?? Workday, payload, "设备故障，HR 认定不追究"), attachments));

    [Fact]
    public async Task Add_Punch_Derives_A_Manual_Punch_That_Revoking_Removes()
    {
        await SeedGroupAsync(Employee);

        var correction = await CreateAsync(new AddPunchPayload(Utc(Workday, "08:00"), PunchKind.Normal));

        var punch = await WithUnitOfWorkAsync(() => _punches.FindAsync(correction.DerivedPunchId!.Value));
        punch!.Source.ShouldBe(PunchSource.Manual);
        punch.ImportBatchId.ShouldBeNull();
        punch.CorrectionId.ShouldBe(correction.Id);
        punch.ExternalRecordId.ShouldStartWith(AttendanceConsts.ManualExternalRecordPrefix);

        await WithUnitOfWorkAsync(async () => await _manager.RevokeAsync(await _corrections.GetAsync(correction.Id), AttendanceTestData.CurrentUserId, "补错了人，重新建"));

        (await WithUnitOfWorkAsync(() => _punches.FindAsync(correction.DerivedPunchId!.Value))).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _corrections.GetAsync(correction.Id))).Status.ShouldBe(CorrectionStatus.Revoked);
    }

    [Fact]
    public async Task Add_Request_Derives_An_Approved_Manual_Leave()
    {
        await SeedGroupAsync(Employee);

        var payload = new AddRequestPayload(RequestKind.Leave, LeaveType.Personal, RequestGranularity.HalfDay, Workday, Workday, DayPart.Morning, DayPart.Afternoon, null, null, 1m, DurationUnit.Days);
        var correction = await CreateAsync(payload);

        var leave = await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().FindAsync(correction.DerivedRequestId!.Value));
        leave!.Status.ShouldBe(ImportedRequestStatus.Approved);
        leave.CorrectionId.ShouldBe(correction.Id);
        leave.ImportBatchId.ShouldBeNull();

        await WithUnitOfWorkAsync(async () => await _manager.RevokeAsync(await _corrections.GetAsync(correction.Id), null, "认定有误重新复核"));

        (await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().FindAsync(correction.DerivedRequestId!.Value)))!
            .Status.ShouldBe(ImportedRequestStatus.Revoked);
    }

    [Fact]
    public async Task Voiding_Requires_An_Existing_Punch_Of_That_Employee()
    {
        await SeedGroupAsync(Employee);

        var missing = await Should.ThrowAsync<BusinessException>(() => CreateAsync(new VoidPunchPayload(Guid.NewGuid(), null, Utc(Workday, "08:00"))));
        missing.Code.ShouldBe(AttendanceErrorCodes.CorrectionTargetPunchNotFound);

        var punch = await PunchAsync(Employee, Workday, "08:00");
        var correction = await CreateAsync(new VoidPunchPayload(punch.Id, punch.ExternalRecordId, punch.PunchTimeUtc));
        correction.DerivedPunchId.ShouldBeNull();
        // 作废不删卡：原始记录留着，核算时才剔除
        (await WithUnitOfWorkAsync(() => _punches.FindAsync(punch.Id))).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_Closed_Period_Rejects_New_Corrections()
    {
        await SeedGroupAsync(Employee);
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync("2025-12", new RecalculatePeriodInput());
        await periods.CloseAsync("2025-12");

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateAsync(new ExcuseDayPayload(AttendanceIssueFlags.Late)));
        ex.Code.ShouldBe(AttendanceErrorCodes.CorrectionPeriodClosed);
    }

    [Fact]
    public async Task Attachments_Are_Hashed_On_Upload()
    {
        await SeedGroupAsync(Employee);
        var bytes = Encoding.UTF8.GetBytes("判责书");
        var expected = Convert.ToHexStringLower(SHA256.HashData(bytes));

        var correction = await CreateAsync(new ExcuseDayPayload(AttendanceIssueFlags.Late), attachments: Attachment("判责书.pdf", bytes));
        var attachment = correction.Attachments.ShouldHaveSingleItem();
        attachment.Sha256.ShouldBe(expected);
        attachment.SizeBytes.ShouldBe(bytes.LongLength);
    }

    private static DayFigures Late(int minutes) => DayFigures.Empty with { IssueFlags = AttendanceIssueFlags.Late, LateMinutes = minutes };

    [Fact]
    public async Task Confirming_And_Revoking_A_Confirmation_Never_Recalculates()
    {
        await SeedGroupAsync(Employee);
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        var days = new List<(DateOnly, DayFigures)> { (Workday, Late(12)), (Workday.AddDays(1), Late(5)) };

        var created = await WithUnitOfWorkAsync(() => _manager.ConfirmAsync(Employee, days, "HR 已核对，数字无误"));

        created.Count.ShouldBe(2);
        created.ShouldAllBe(c => c.Status == CorrectionStatus.Active && c.Kind == CorrectionKind.Confirm && c.DateFrom == c.DateTo);
        created.Select(c => c.DateFrom).ShouldBe(new[] { Workday, Workday.AddDays(1) });
        ((ConfirmPayload)created[0].ReadPayload()).LateMinutes.ShouldBe(12);

        await WithUnitOfWorkAsync(async () => await _manager.RevokeAsync(await _corrections.GetAsync(created[0].Id), AttendanceTestData.CurrentUserId, "确认点错了日子"));
        (await WithUnitOfWorkAsync(() => _corrections.GetAsync(created[0].Id))).Status.ShouldBe(CorrectionStatus.Revoked);
        capture.Captured.ShouldBeEmpty();
    }

    private static CorrectionAttachmentSource Attachment(string fileName, byte[] bytes, string contentType = "application/pdf")
        => new(fileName, contentType, new MemoryStream(bytes));
}
