using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Correction;

/// <summary>人工纠正的落库与撤回。纠正本身只是一条记录，真正参与核算的是它派生出的打卡 / 假勤单与豁免标志。</summary>
public class CorrectionManager : DomainService
{
    private readonly ICorrectionRepository _corrections;
    private readonly IPunchRecordRepository _punches;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IClosedPeriodGuard _closed;
    private readonly IBlobContainer<CorrectionAttachmentContainer> _blobs;
    private readonly IBackgroundJobManager _jobs;
    private readonly IScheduleOverrideRepository _overrides;

    public CorrectionManager(ICorrectionRepository corrections, IPunchRecordRepository punches, ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips,
        IClosedPeriodGuard closed, IBlobContainer<CorrectionAttachmentContainer> blobs, IBackgroundJobManager jobs, IScheduleOverrideRepository overrides)
    {
        _corrections = corrections; _punches = punches; _leaves = leaves; _outings = outings; _trips = trips;
        _closed = closed; _blobs = blobs; _jobs = jobs; _overrides = overrides;
    }

    public virtual async Task<AttendanceCorrection> CreateAsync(CorrectionDraft draft, IReadOnlyList<CorrectionAttachmentSource> attachments)
    {
        await ThrowIfClosedAsync(draft.DateFrom, draft.DateTo);

        var correction = new AttendanceCorrection(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, draft.DateFrom, draft.DateTo, draft.Payload, draft.Reason);
        await DeriveAsync(correction, draft);
        await StoreAttachmentsAsync(correction, attachments);
        // 重算作业可能在本 UoW 提交前被同步执行器拾取，先落库保证它读得到这条纠正与派生记录
        await _corrections.InsertAsync(correction, autoSave: true);
        await EnqueueRecalculationAsync(correction);
        return correction;
    }

    /// <summary>批量补卡：每张卡一条补卡纠正，整批先过封账校验，任何一张落在封账周期内都整批拒绝。
    /// 重算按人合并成一条作业，范围是这人最早补卡日前一天到最晚补卡日后一天，与单条补卡前后各多算一天同一口径。</summary>
    public virtual async Task<List<AttendanceCorrection>> CreatePunchesAsync(IReadOnlyList<CorrectionDraft> drafts)
    {
        if (drafts.Count == 0) throw new ArgumentException("drafts 不能为空", nameof(drafts));
        if (drafts.Any(d => d.Payload is not AddPunchPayload)) throw new ArgumentException("只能是补卡", nameof(drafts));
        await ThrowIfClosedAsync(drafts.Min(d => d.DateFrom), drafts.Max(d => d.DateTo));

        var created = new List<AttendanceCorrection>(drafts.Count);
        foreach (var draft in drafts)
        {
            var correction = new AttendanceCorrection(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, draft.DateFrom, draft.DateTo, draft.Payload, draft.Reason);
            await DeriveAsync(correction, draft);
            await _corrections.InsertAsync(correction, autoSave: true);
            created.Add(correction);
        }
        foreach (var person in created.GroupBy(c => c.EmployeeId))
            await _jobs.EnqueueAsync(new RecalculateAfterCorrectionArgs(CurrentTenant.Id, person.Key, person.Min(c => c.DateFrom).AddDays(-1), person.Max(c => c.DateTo).AddDays(1)));
        return created;
    }

    /// <summary>批量豁免：每天一条豁免判定纠正，与手工豁免同样落库、同样可撤销；整批先过封账校验，任何一天落在封账周期内都整批拒绝。
    /// 重算按人合并成一条作业，范围是这人最早到最晚的豁免日。</summary>
    public virtual async Task<List<AttendanceCorrection>> CreateExcusalsAsync(IReadOnlyList<CorrectionDraft> drafts)
    {
        if (drafts.Count == 0) throw new ArgumentException("drafts 不能为空", nameof(drafts));
        if (drafts.Any(d => d.Payload is not ExcuseDayPayload)) throw new ArgumentException("只能是豁免判定", nameof(drafts));
        await ThrowIfClosedAsync(drafts.Min(d => d.DateFrom), drafts.Max(d => d.DateTo));

        var created = new List<AttendanceCorrection>(drafts.Count);
        foreach (var draft in drafts)
        {
            var correction = new AttendanceCorrection(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, draft.DateFrom, draft.DateTo, draft.Payload, draft.Reason);
            await _corrections.InsertAsync(correction, autoSave: true);
            created.Add(correction);
        }
        foreach (var person in created.GroupBy(c => c.EmployeeId))
            await _jobs.EnqueueAsync(new RecalculateAfterCorrectionArgs(CurrentTenant.Id, person.Key, person.Min(c => c.DateFrom), person.Max(c => c.DateTo)));
        return created;
    }

    /// <summary>每天一条确认，整段先过封账校验，任何一天落在封账周期内都整次拒绝；确认不改数字，不派生记录也不重算。</summary>
    public virtual async Task<List<AttendanceCorrection>> ConfirmAsync(Guid employeeId, IReadOnlyList<(DateOnly Date, DayFigures Figures)> days, string reason)
    {
        if (days.Count == 0) throw new ArgumentException("days 不能为空", nameof(days));
        await ThrowIfClosedAsync(days.Min(d => d.Date), days.Max(d => d.Date));

        var created = new List<AttendanceCorrection>(days.Count);
        foreach (var (date, figures) in days)
        {
            var correction = new AttendanceCorrection(GuidGenerator.Create(), CurrentTenant.Id, employeeId, date, date, ConfirmPayload.From(figures), reason);
            await _corrections.InsertAsync(correction, autoSave: true);
            created.Add(correction);
        }
        return created;
    }

    /// <summary>批量撤销确认：整段先过封账校验，任何一天落在封账周期内都整次拒绝；确认不改数字，所以不入队重算。</summary>
    public virtual async Task RevokeConfirmationsAsync(IReadOnlyList<AttendanceCorrection> confirmations, Guid? userId, string reason)
    {
        if (confirmations.Count == 0) throw new ArgumentException("confirmations 不能为空", nameof(confirmations));
        await ThrowIfClosedAsync(confirmations.Min(c => c.DateFrom), confirmations.Max(c => c.DateTo));

        foreach (var confirmation in confirmations)
        {
            confirmation.Revoke(userId, reason, Clock.Now);
            await _corrections.UpdateAsync(confirmation, autoSave: true);
        }
        // 确认班次不符的天时一并写了确认排班；撤销确认就是收回「排班是对的」这个判断，这天回到班次不符
        foreach (var byEmployee in confirmations.GroupBy(c => c.EmployeeId))
        {
            var dates = byEmployee.Select(c => c.DateFrom).ToHashSet();
            var schedules = (await _corrections.GetListByEmployeeAsync(byEmployee.Key, dates.Min(), dates.Max(), activeOnly: true))
                .Where(c => c.Kind == CorrectionKind.ConfirmSchedule && dates.Contains(c.DateFrom));
            foreach (var schedule in schedules) await RevokeAsync(schedule, userId, reason);
        }
    }

    /// <summary>判定变化导致确认失效时由系统撤销，没有操作人。</summary>
    public virtual async Task RevokeBySystemAsync(AttendanceCorrection correction, string reason)
    {
        correction.Revoke(null, reason, Clock.Now);
        await _corrections.UpdateAsync(correction, autoSave: true);
    }

    public virtual async Task RevokeAsync(AttendanceCorrection correction, Guid? userId, string reason)
    {
        await EnsureRevocableAsync(correction);
        correction.Revoke(userId, reason, Clock.Now);

        if (correction.DerivedPunchId is { } punchId)
        {
            var punch = await _punches.FindAsync(punchId);
            if (punch != null) await _punches.DeleteAsync(punch, autoSave: true);
        }
        if (correction.DerivedRequestId is { } requestId && correction.ReadPayload() is AddRequestPayload payload)
        {
            var request = await FindRequestAsync(payload.Kind, requestId);
            if (request != null)
            {
                request.SetStatus(ImportedRequestStatus.Revoked);
                await UpdateRequestAsync(request);
            }
        }
        if (correction.Kind == CorrectionKind.ClerkDay
            && await _overrides.FindAsync(ScheduleOverrideScope.Employee, correction.EmployeeId, correction.DateFrom) is { } schedule && schedule.CorrectionId == correction.Id)
            await _overrides.DeleteAsync(schedule, autoSave: true);
        await _corrections.UpdateAsync(correction, autoSave: true);
        if (correction.Kind is not (CorrectionKind.Confirm or CorrectionKind.KeepSystem)) await EnqueueRecalculationAsync(correction);
    }

    /// <summary>以文员为准一并排上的班被 HR 删掉或改成不上班：这条选择随之失效，这天重算、回到待处理。</summary>
    /// <param name="correctionIds">被删掉或改掉的覆盖上记的纠正。</param>
    public virtual async Task RevokeForRemovedSchedulesAsync(IEnumerable<Guid> correctionIds, Guid? userId)
    {
        foreach (var correctionId in correctionIds.Distinct())
        {
            var correction = await _corrections.FindAsync(correctionId);
            if (correction is not { Status: CorrectionStatus.Active }) continue;
            await RevokeAsync(correction, userId, "以文员为准排上的班已在排班里撤掉");
        }
    }

    /// <summary>作废与作废预览共用的前置校验：封账周期内的纠正不能作废，已作废的也不能再作废。</summary>
    public virtual async Task EnsureRevocableAsync(AttendanceCorrection correction)
    {
        await ThrowIfClosedAsync(correction.DateFrom, correction.DateTo);
        if (correction.Status == CorrectionStatus.Revoked) throw new BusinessException(AttendanceErrorCodes.CorrectionAlreadyRevoked);
    }

    /// <summary>附件只增不删，作废后仍可下载。</summary>
    public virtual async Task<Stream> OpenAttachmentAsync(CorrectionAttachment attachment)
        => await _blobs.GetAsync(attachment.BlobName);

    /// <summary>区间与任何已封账周期相交就抛 CorrectionPeriodClosed；预览与执行共用这一道校验。</summary>
    public virtual async Task EnsureNotClosedAsync(DateOnly from, DateOnly to) => await ThrowIfClosedAsync(from, to);

    private async Task ThrowIfClosedAsync(DateOnly from, DateOnly to)
    {
        var hit = (await _closed.GetClosedRangesAsync(from, to)).FirstIntersecting(from, to);
        if (hit != null) throw new BusinessException(AttendanceErrorCodes.CorrectionPeriodClosed).WithData("Code", hit.Code);
    }

    private async Task DeriveAsync(AttendanceCorrection correction, CorrectionDraft draft)
    {
        switch (draft.Payload)
        {
            case AddPunchPayload p:
            {
                var punch = CorrectionDerivation.BuildPunch(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, p, CorrectionDerivation.ExternalRecordId(correction.Id), draft.Reason);
                punch.LinkCorrection(correction.Id);
                await _punches.InsertAsync(punch, autoSave: true);
                correction.LinkDerived(punch.Id, null);
                break;
            }
            case VoidPunchPayload p:
            {
                var target = await _punches.FindAsync(p.PunchId)
                    ?? (string.IsNullOrWhiteSpace(p.ExternalRecordId) ? null : await _punches.FindByExternalRecordIdAsync(draft.EmployeeId, p.ExternalRecordId!));
                if (target == null || target.EmployeeId != draft.EmployeeId) throw new BusinessException(AttendanceErrorCodes.CorrectionTargetPunchNotFound);
                break;
            }
            case AddRequestPayload p:
            {
                var request = CorrectionDerivation.BuildRequest(GuidGenerator.Create(), CurrentTenant.Id, draft.EmployeeId, p, CorrectionDerivation.ExternalRecordId(correction.Id));
                request.SetApprovalInfo(null, Clock.Now, draft.Reason, null);
                request.LinkCorrection(correction.Id);
                await InsertRequestAsync(request);
                correction.LinkDerived(null, request.Id);
                break;
            }
            case ClerkDayPayload { WorkdayShiftId: { } shiftId }:
            {
                // 与在排班页给这个人这天排上班同一条路：员工覆盖，重算作业先重排再核算
                if (await _overrides.FindAsync(ScheduleOverrideScope.Employee, draft.EmployeeId, draft.DateFrom) != null)
                    throw new BusinessException(AttendanceErrorCodes.FrontlineClerkDayUnavailable)
                        .WithData("Date", draft.DateFrom.ToString("yyyy-MM-dd")).WithData("Reason", "HR 已在排班里单独给这个人这天排过");
                var schedule = new ScheduleOverride(GuidGenerator.Create(), CurrentTenant.Id, ScheduleOverrideScope.Employee, draft.EmployeeId, draft.DateFrom,
                    ScheduleOverrideKind.ScheduledWorkday, shiftId, draft.Reason).LinkCorrection(correction.Id);
                await _overrides.InsertAsync(schedule, autoSave: true);
                break;
            }
        }
    }

    private async Task StoreAttachmentsAsync(AttendanceCorrection correction, IReadOnlyList<CorrectionAttachmentSource> attachments)
    {
        foreach (var source in attachments)
        {
            using var buffer = new MemoryStream();
            await source.Content.CopyToAsync(buffer);
            var bytes = buffer.ToArray();
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var attachmentId = GuidGenerator.Create();
            var blobName = $"{correction.Id:N}/{attachmentId:N}";
            // 先让聚合校验大小与类型，校验不过就不该有 Blob 留下来
            correction.AddAttachment(attachmentId, source.FileName, source.ContentType ?? string.Empty, bytes.LongLength, sha256, blobName);
            await _blobs.SaveAsync(blobName, bytes);
        }
    }

    private async Task EnqueueRecalculationAsync(AttendanceCorrection correction)
    {
        // 选系统时长就是核算本来的结果，不改数字；从企微改回系统时，撤掉企微那条已经入队重算
        if (correction.Kind == CorrectionKind.LeaveDuration && correction.ReadPayload() is LeaveDurationPayload { Side: LeaveDurationSide.System }) return;
        // 以系统为准只记结论，不改数字
        if (correction.Kind == CorrectionKind.KeepSystem) return;
        // 零点之后的卡可能落在前一天夜班的归属窗口里；判班次与打卡不符要看卡对，一张卡也会改变次日的卡配不配得上对。
        // 所以补卡、作废卡前后各多算一天；封账日核算时会被跳过
        var punchKind = correction.Kind is CorrectionKind.AddPunch or CorrectionKind.VoidPunch;
        var from = punchKind ? correction.DateFrom.AddDays(-1) : correction.DateFrom;
        var to = punchKind ? correction.DateTo.AddDays(1) : correction.DateTo;
        await _jobs.EnqueueAsync(new RecalculateAfterCorrectionArgs(CurrentTenant.Id, correction.EmployeeId, from, to));
    }

    private async Task<ImportedRequestBase?> FindRequestAsync(RequestKind kind, Guid id) => kind switch
    {
        RequestKind.Leave => await _leaves.FindAsync(id),
        RequestKind.Outing => await _outings.FindAsync(id),
        RequestKind.BusinessTrip => await _trips.FindAsync(id),
        _ => null
    };

    private async Task InsertRequestAsync(ImportedRequestBase request)
    {
        switch (request)
        {
            case LeaveRequest l: await _leaves.InsertAsync(l, autoSave: true); break;
            case OutingRequest o: await _outings.InsertAsync(o, autoSave: true); break;
            case BusinessTripRequest t: await _trips.InsertAsync(t, autoSave: true); break;
        }
    }

    private async Task UpdateRequestAsync(ImportedRequestBase request)
    {
        switch (request)
        {
            case LeaveRequest l: await _leaves.UpdateAsync(l, autoSave: true); break;
            case OutingRequest o: await _outings.UpdateAsync(o, autoSave: true); break;
            case BusinessTripRequest t: await _trips.UpdateAsync(t, autoSave: true); break;
        }
    }
}
