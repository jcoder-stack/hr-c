using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using JcStack.Attendance.Users;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Auditing;
using Volo.Abp.Content;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Correction;

[Authorize(AttendancePermissions.Corrections.Default)]
public class CorrectionAppService : AttendanceAppService, ICorrectionAppService
{
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionManager _manager;
    private readonly CorrectionPresenter _presenter;
    private readonly AttendanceDayManager _days;
    private readonly IPunchRecordRepository _punches;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly PeriodManager _periods;
    private readonly PeriodExporter _exporter;
    private readonly IAuditingManager _auditing;
    private readonly IAttendanceDayRepository _attendanceDays;
    private readonly IUserDisplayNameResolver _userNames;

    public CorrectionAppService(ICorrectionRepository corrections, CorrectionManager manager, CorrectionPresenter presenter, AttendanceDayManager days, IPunchRecordRepository punches,
        ITenantTimeZoneProvider tenantTimeZone, PeriodManager periods, PeriodExporter exporter, IAuditingManager auditing, IAttendanceDayRepository attendanceDays,
        IUserDisplayNameResolver userNames)
    {
        _corrections = corrections; _manager = manager; _presenter = presenter; _days = days; _punches = punches;
        _tenantTimeZone = tenantTimeZone; _periods = periods; _exporter = exporter; _auditing = auditing; _attendanceDays = attendanceDays;
        _userNames = userNames;
    }

    public virtual async Task<CorrectionDto> GetAsync(Guid id)
        => (await _presenter.ToDtosAsync(new[] { await _corrections.GetAsync(id) })).Single();

    public virtual async Task<PagedResultDto<CorrectionDto>> GetListAsync(GetCorrectionListInput input)
    {
        var count = await _corrections.GetCountAsync(input.From, input.To, input.EmployeeId, input.Kind, input.Status);
        var rows = await _corrections.GetPagedListAsync(input.From, input.To, input.EmployeeId, input.Kind, input.Status, input.SkipCount, input.MaxResultCount, input.Sorting);
        return new PagedResultDto<CorrectionDto>(count, await _presenter.ToDtosAsync(rows));
    }

    public virtual async Task<ListResultDto<CorrectionDto>> GetByEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to)
        => new(await _presenter.ToDtosAsync(await _corrections.GetListByEmployeeAsync(employeeId, from, to, activeOnly: false)));

    /// <summary>干跑，不落库也不入队：抽屉里先看清这条纠正会把哪几天改成什么，再决定要不要建。</summary>
    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<CorrectionPreviewDto> PreviewAsync(CreateCorrectionDto input)
    {
        // 预览要的就是这个合计，草稿里的时长既不落库也不参与干跑，不必先算一遍
        var draft = await ToDraftAsync(input, resolveDuration: false);
        var (days, appliedMinutes, appliedDays) = await DryRunAsync(draft);
        var (duration, unit) = SuggestDuration(appliedMinutes, appliedDays);
        return new CorrectionPreviewDto
        {
            Days = ToPreviewDays(days),
            TotalAppliedMinutes = appliedMinutes,
            SuggestedDuration = duration,
            SuggestedUnit = unit
        };
    }

    /// <summary>干跑作废：逐日给出现状与作废后的对照。时长建议只对新建补假勤单有意义，这里置 0。</summary>
    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task<CorrectionPreviewDto> PreviewRevokeAsync(Guid id)
    {
        var correction = await _corrections.GetAsync(id);
        await _manager.EnsureRevocableAsync(correction);
        if (correction.Kind == CorrectionKind.Confirm) return await PreviewRevokeConfirmAsync(correction);
        return new CorrectionPreviewDto
        {
            Days = ToPreviewDays(await _days.PreviewRevokeAsync(correction)),
            TotalAppliedMinutes = 0,
            SuggestedDuration = 0m,
            SuggestedUnit = DurationUnit.Hours
        };
    }

    /// <summary>确认不改数字，撤销只是回到未复核：不跑干跑核算，直接用当天现有数字前后各给一份。</summary>
    private async Task<CorrectionPreviewDto> PreviewRevokeConfirmAsync(AttendanceCorrection correction)
    {
        var day = await _attendanceDays.FindAsync(correction.EmployeeId, correction.DateFrom);
        var days = day == null
            ? new List<CorrectionPreviewDay>()
            : new List<CorrectionPreviewDay> { new(day.Date, day.Figures, day.Figures) };
        return new CorrectionPreviewDto
        {
            Days = ToPreviewDays(days), TotalAppliedMinutes = 0, SuggestedDuration = 0m, SuggestedUnit = DurationUnit.Hours, ReviewOnly = true
        };
    }

    /// <summary>列出这个人周期内可以确认无误的日子：有异常、且当天没有任何生效中的纠正。</summary>
    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<ConfirmPreviewDto> PreviewConfirmAsync(ConfirmDaysInput input)
    {
        var (preview, _, period) = await ResolveConfirmAsync(input);
        // 与执行同一口径：预览放行的东西执行时不能再被封账拒绝
        if (preview.Confirmable.Count > 0) await _manager.EnsureNotClosedAsync(preview.Confirmable.Min(d => d.Date), preview.Confirmable.Max(d => d.Date));
        else await _manager.EnsureNotClosedAsync(period.DateFrom, period.DateTo);
        return preview;
    }

    /// <summary>执行时重新求一遍可确认集合，只确认此刻仍可确认的日子；封账周期内的日子整次拒绝。</summary>
    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<ConfirmResultDto> ConfirmAsync(ConfirmDaysInput input)
    {
        var (preview, figures, _) = await ResolveConfirmAsync(input);
        if (preview.Confirmable.Count == 0) throw new BusinessException(AttendanceErrorCodes.CorrectionNothingToConfirm);
        var shifts = (await _attendanceDays.GetListAsync(input.EmployeeId, preview.Confirmable.Min(d => d.Date), preview.Confirmable.Max(d => d.Date)))
            .ToDictionary(d => d.Date, d => d.ShiftId);

        // 班次不符的天先确认排班；它触发的重算会得出预演的数字，确认快照用的就是那份，重算后不会被当成判定已变而撤销
        foreach (var day in preview.Confirmable.Where(d => d.ConfirmsSchedule))
            await _manager.CreateAsync(ScheduleDraft(input, day.Date, shifts[day.Date]), Array.Empty<CorrectionAttachmentSource>());
        var created = await _manager.ConfirmAsync(input.EmployeeId, preview.Confirmable.Select(d => (d.Date, figures[d.Date])).ToList(), input.Reason);
        return new ConfirmResultDto { ConfirmedCount = created.Count, Dates = created.Select(c => c.DateFrom).ToList() };
    }

    /// <summary>列出这个人周期内仍生效的确认，预览口径与执行一致；只涉及确认，同一天的补卡等其他纠正不受影响。</summary>
    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task<RevokeConfirmPreviewDto> PreviewRevokeConfirmationsAsync(ConfirmDaysInput input)
    {
        var (preview, _, period) = await ResolveRevokeConfirmationsAsync(input);
        if (preview.Revocable.Count > 0) await _manager.EnsureNotClosedAsync(preview.Revocable.Min(d => d.Date), preview.Revocable.Max(d => d.Date));
        else await _manager.EnsureNotClosedAsync(period.DateFrom, period.DateTo);
        return preview;
    }

    /// <summary>执行时重新取一遍仍生效的确认，别处已经撤掉的不再碰；一条都没有就报错。</summary>
    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task<RevokeConfirmResultDto> RevokeConfirmationsAsync(ConfirmDaysInput input)
    {
        var (_, confirmations, _) = await ResolveRevokeConfirmationsAsync(input);
        if (confirmations.Count == 0) throw new BusinessException(AttendanceErrorCodes.CorrectionNothingToRevoke);

        await _manager.RevokeConfirmationsAsync(confirmations, CurrentUser.Id, input.Reason);
        return new RevokeConfirmResultDto { RevokedCount = confirmations.Count, Dates = confirmations.Select(c => c.DateFrom).ToList() };
    }

    private async Task<(RevokeConfirmPreviewDto Preview, List<AttendanceCorrection> Confirmations, AttendancePeriod Period)> ResolveRevokeConfirmationsAsync(ConfirmDaysInput input)
    {
        var period = await _periods.GetRequiredAsync(input.PeriodCode);
        var active = await _corrections.GetActiveConfirmationsAsync(input.EmployeeId, period.DateFrom, period.DateTo);

        var named = input.Dates is { Count: > 0 };
        var wanted = named ? input.Dates!.ToHashSet() : null;
        var confirmations = active
            .Where(c => wanted == null || wanted.Contains(c.DateFrom))
            .OrderBy(c => c.DateFrom).ThenBy(c => c.CreationTime)
            .ToList();

        var names = await _userNames.ResolveAsync(confirmations.Where(c => c.CreatorId.HasValue).Select(c => c.CreatorId!.Value).Distinct().ToList());
        var preview = new RevokeConfirmPreviewDto();
        foreach (var c in confirmations)
        {
            var p = (ConfirmPayload)c.ReadPayload();
            preview.Revocable.Add(new RevokeConfirmDayDto
            {
                Date = c.DateFrom, CorrectionId = c.Id,
                Verdict = ConfirmPayload.Describe(p.Flags, p.LateMinutes, p.EarlyLeaveMinutes, p.AbsentMinutes),
                ConfirmedByName = c.CreatorId.HasValue ? names.GetValueOrDefault(c.CreatorId.Value) : null,
                ConfirmedAtUtc = c.CreationTime
            });
        }
        if (named)
        {
            var revocableDates = confirmations.Select(c => c.DateFrom).ToHashSet();
            foreach (var date in wanted!.OrderBy(d => d))
            {
                if (date < period.DateFrom || date > period.DateTo) preview.Skipped.Add(new RevokeConfirmSkippedDayDto { Date = date, Reason = RevokeConfirmSkipReason.OutsidePeriod });
                else if (!revocableDates.Contains(date)) preview.Skipped.Add(new RevokeConfirmSkippedDayDto { Date = date, Reason = RevokeConfirmSkipReason.NotConfirmed });
            }
        }
        return (preview, confirmations, period);
    }

    private static CorrectionDraft ScheduleDraft(ConfirmDaysInput input, DateOnly date, Guid? shiftId)
        => new(input.EmployeeId, date, date, new ConfirmSchedulePayload(shiftId), input.Reason);

    private async Task<(ConfirmPreviewDto Preview, Dictionary<DateOnly, DayFigures> Figures, AttendancePeriod Period)> ResolveConfirmAsync(ConfirmDaysInput input)
    {
        var period = await _periods.GetRequiredAsync(input.PeriodCode);
        var days = (await _attendanceDays.GetListAsync(input.EmployeeId, period.DateFrom, period.DateTo)).ToDictionary(d => d.Date);
        var active = await _corrections.GetListByEmployeeAsync(input.EmployeeId, period.DateFrom, period.DateTo, activeOnly: true);

        // 任何一种生效纠正都算「已处理」；其中有确认的算已确认，其余算已纠正。
        // 确认排班不算：它总与确认一起写，确认被系统撤销后这天要能再确认
        ConfirmSkipReason? Handled(DateOnly date)
        {
            var covering = active.Where(c => c.DateFrom <= date && date <= c.DateTo && c.Kind != CorrectionKind.ConfirmSchedule).ToList();
            if (covering.Count == 0) return null;
            return covering.Any(c => c.Kind == CorrectionKind.Confirm) ? ConfirmSkipReason.Confirmed : ConfirmSkipReason.Corrected;
        }

        var preview = new ConfirmPreviewDto();
        var figures = new Dictionary<DateOnly, DayFigures>();
        var named = input.Dates is { Count: > 0 };
        var candidates = named ? input.Dates!.Distinct().OrderBy(d => d).ToList() : days.Keys.OrderBy(d => d).ToList();
        foreach (var date in candidates)
        {
            ConfirmSkipReason? skip = null;
            if (date < period.DateFrom || date > period.DateTo) skip = ConfirmSkipReason.OutsidePeriod;
            else if (!days.TryGetValue(date, out var day) || day.Figures.IssueFlags == AttendanceIssueFlags.None) skip = ConfirmSkipReason.NoIssue;
            else skip = Handled(date);
            // 班次不符一确认就改按排班计入判罚、改月报数字，整期批量确认不替 HR 做这个决定
            if (skip == null && !named && days[date].Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch)) skip = ConfirmSkipReason.ShiftMismatch;

            if (skip is { } reason)
            {
                // 整周期模式只报告被纠正或确认挡掉的异常日，正常日不列
                if (named || skip != ConfirmSkipReason.NoIssue && skip != ConfirmSkipReason.OutsidePeriod) preview.Skipped.Add(new ConfirmSkippedDayDto { Date = date, Reason = reason });
                continue;
            }
            var f = days[date].Figures;
            var confirmsSchedule = f.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch);
            if (confirmsSchedule) f = (await _days.PreviewCorrectionAsync(ScheduleDraft(input, date, days[date].ShiftId))).Single(d => d.Date == date).After;
            figures[date] = f;
            preview.Confirmable.Add(new ConfirmDayDto
            {
                Date = date, IssueFlags = f.IssueFlags, LateMinutes = f.LateMinutes, EarlyLeaveMinutes = f.EarlyLeaveMinutes, AbsentMinutes = f.AbsentMinutes,
                Verdict = ConfirmPayload.Describe(f.IssueFlags, f.LateMinutes, f.EarlyLeaveMinutes, f.AbsentMinutes),
                ConfirmsSchedule = confirmsSchedule
            });
        }
        return (preview, figures, period);
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task<CorrectionDto> CreateAsync(CreateCorrectionInput input)
    {
        var draft = await ToDraftAsync(input);
        var sources = new List<CorrectionAttachmentSource>();
        var streams = new List<Stream>();
        try
        {
            foreach (var file in input.Attachments ?? new List<IRemoteStreamContent>())
            {
                if (file.ContentLength > AttendanceConsts.MaxCorrectionAttachmentBytes)
                    throw new BusinessException(AttendanceErrorCodes.CorrectionAttachmentInvalid).WithData("Reason", $"{file.FileName} 超出大小上限");
                var stream = file.GetStream();
                streams.Add(stream);
                sources.Add(new CorrectionAttachmentSource(TextClip.Clip(file.FileName ?? "attachment", AttendanceConsts.MaxFileNameLength)!, file.ContentType, stream));
            }
            var correction = await _manager.CreateAsync(draft, sources);
            return (await _presenter.ToDtosAsync(new[] { correction })).Single();
        }
        finally
        {
            foreach (var stream in streams) await stream.DisposeAsync();
        }
    }

    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task<CorrectionDto> RevokeAsync(Guid id, RevokeCorrectionInput input)
    {
        var correction = await _corrections.GetAsync(id);
        await _manager.RevokeAsync(correction, CurrentUser.Id, input.Reason);
        return (await _presenter.ToDtosAsync(new[] { correction })).Single();
    }

    public virtual async Task<IRemoteStreamContent> DownloadAttachmentAsync(Guid id, Guid attachmentId)
    {
        var correction = await _corrections.GetAsync(id);
        var attachment = correction.Attachments.FirstOrDefault(a => a.Id == attachmentId)
            ?? throw new EntityNotFoundException(typeof(CorrectionAttachment), attachmentId);
        // 附件是追查用的证据，谁取走过要能查到
        _auditing.Current?.Log.Comments.Add($"下载纠正附件 {correction.Id}/{attachment.Id} {attachment.FileName}");

        var stream = await _manager.OpenAttachmentAsync(attachment);
        return new RemoteStreamContent(stream, attachment.FileName, attachment.ContentType);
    }

    public virtual async Task<IRemoteStreamContent> ExportAsync(string periodCode)
    {
        var period = await _periods.GetRequiredAsync(periodCode);
        var (headers, rows) = await _exporter.BuildCorrectionRowsAsync(period);
        return new RemoteStreamContent(new MemoryStream(CsvWriter.Write(headers, rows)), $"attendance-corrections-{periodCode}.csv", "text/csv");
    }

    /// <summary>日期跟着载荷走而不是跟着请求里的 DateFrom/DateTo：同一条纠正只能有一个日期口径。</summary>
    /// <param name="resolveDuration">补假勤单没填时长时是否干跑求出来。预览不需要，它自己就会算出同一个数。</param>
    private async Task<CorrectionDraft> ToDraftAsync(CreateCorrectionDto input, bool resolveDuration = true)
    {
        var tz = await _tenantTimeZone.GetAsync();
        switch (input.Kind)
        {
            case CorrectionKind.AddPunch:
            {
                var local = Require(input.PunchAtLocal, "打卡时刻");
                var date = DateOnly.FromDateTime(local);
                var at = ToUtc(local, tz);
                var kind = input.PunchKind ?? PunchKind.Normal;
                // 不传就不指定，让载荷自己的缺省生效，默认值只有那一处
                var payload = input.CountAsMakeup is { } count ? new AddPunchPayload(at, kind, count, input.PunchSide) : new AddPunchPayload(at, kind, Side: input.PunchSide);
                return new CorrectionDraft(input.EmployeeId, date, date, payload, Reason(input));
            }
            case CorrectionKind.VoidPunch:
            {
                var punchId = Require(input.PunchId, "要作废的打卡");
                var punch = await _punches.FindAsync(punchId);
                if (punch == null || punch.EmployeeId != input.EmployeeId) throw new BusinessException(AttendanceErrorCodes.CorrectionTargetPunchNotFound);
                var date = DateOnly.FromDateTime(LocalTime.ToLocal(punch.PunchTimeUtc, tz));
                return new CorrectionDraft(input.EmployeeId, date, date, new VoidPunchPayload(punch.Id, punch.ExternalRecordId, punch.PunchTimeUtc), Reason(input));
            }
            case CorrectionKind.AddRequest:
            {
                if (input.DateTo < input.DateFrom) throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", "结束日期早于开始日期");
                var kind = Require(input.RequestKind, "申请类型");
                // 不填粒度就按半天计：整天 = 上午到下午，这是企微导入里最常见的形态
                var granularity = input.Granularity ?? RequestGranularity.HalfDay;
                var halfDay = granularity == RequestGranularity.HalfDay;
                AddRequestPayload Build(decimal duration, DurationUnit unit) => new(kind, input.LeaveType, granularity, input.DateFrom, input.DateTo,
                    input.StartPart ?? (halfDay ? DayPart.Morning : null), input.EndPart ?? (halfDay ? DayPart.Afternoon : null),
                    input.StartLocal.HasValue ? ToUtc(input.StartLocal.Value, tz) : null,
                    input.EndLocal.HasValue ? ToUtc(input.EndLocal.Value, tz) : null,
                    duration, unit);

                var stated = input.StatedDuration;
                var statedUnit = input.StatedUnit ?? DurationUnit.Hours;
                if (stated == null && resolveDuration)
                {
                    // 时长不填就由这个人的班次与口径算出来。干跑本身不读 StatedDuration，先拿 0 占位跑一遍再按结果重建载荷
                    var (_, minutes, days) = await DryRunAsync(new CorrectionDraft(input.EmployeeId, input.DateFrom, input.DateTo, Build(0m, statedUnit), Reason(input)));
                    (stated, statedUnit) = SuggestDuration(minutes, days);
                }
                return new CorrectionDraft(input.EmployeeId, input.DateFrom, input.DateTo, Build(stated ?? 0m, statedUnit), Reason(input));
            }
            case CorrectionKind.ExcuseDay:
            {
                var flags = Require(input.ExcusedFlags, "要豁免的异常");
                if (flags == AttendanceIssueFlags.None) throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", "至少勾一项异常");
                if (input.DateTo < input.DateFrom) throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", "结束日期早于开始日期");
                return new CorrectionDraft(input.EmployeeId, input.DateFrom, input.DateTo, new ExcuseDayPayload(flags), Reason(input));
            }
            default:
                throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", input.Kind.ToString());
        }
    }

    /// <summary>干跑一条草稿，同时给出每天的前后对照与这条纠正新增的有效时长：预览与新建共用一套算法。
    /// 天数按月报的口径逐日折算（各天按自己的班次分钟、单日封顶 1 天），抽屉与月报才会是同一个数。</summary>
    private async Task<(List<CorrectionPreviewDay> Days, int AppliedMinutes, decimal AppliedDays)> DryRunAsync(CorrectionDraft draft)
    {
        var days = await _days.PreviewCorrectionAsync(draft);
        if (draft.Payload is not AddRequestPayload payload) return (days, 0, 0m);

        var standardWorkday = await SettingProvider.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);
        var minutes = 0;
        var share = 0m;
        foreach (var day in days)
        {
            var added = AppliedMinutes(day.After, payload.Kind) - AppliedMinutes(day.Before, payload.Kind);
            minutes += added;
            share += PeriodSummarizer.DayShare(added, day.After.ScheduledMinutes, standardWorkday);
        }
        return (days, minutes, Math.Round(share, 2, MidpointRounding.AwayFromZero));
    }

    private static List<CorrectionPreviewDayDto> ToPreviewDays(IEnumerable<CorrectionPreviewDay> days)
        => days.Select(d => new CorrectionPreviewDayDto
        {
            Date = d.Date, Before = DayFiguresMapper.ToDto(d.Before), After = DayFiguresMapper.ToDto(d.After), Changed = d.Before != d.After
        }).ToList();

    private static int AppliedMinutes(DayFigures figures, RequestKind kind) => kind switch
    {
        RequestKind.Leave => figures.LeaveMinutes,
        RequestKind.Outing => figures.OutingMinutes,
        RequestKind.BusinessTrip => figures.BusinessTripMinutes,
        _ => 0
    };

    /// <summary>满一天就按天报，不足一天按小时。抽屉里预填的就是这个值，HR 可以按线下批的口径改。</summary>
    private static (decimal Duration, DurationUnit Unit) SuggestDuration(int minutes, decimal days)
        => days >= 1m
            ? (days, DurationUnit.Days)
            : (Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero), DurationUnit.Hours);

    private static string Reason(CreateCorrectionDto input) => input.Reason ?? string.Empty;

    private static DateTime ToUtc(DateTime local, TimeZoneInfo tz) => LocalTime.ToUtc(DateOnly.FromDateTime(local), local.TimeOfDay, tz);

    private static T Require<T>(T? value, string what) where T : struct
        => value ?? throw new BusinessException(AttendanceErrorCodes.CorrectionPayloadInvalid).WithData("Reason", $"缺少{what}");
}
