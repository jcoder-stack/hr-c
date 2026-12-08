using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;
using JcStack.Attendance.Users;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Correction;

/// <summary>纠正记录 → DTO。列表、员工逐日页与导出共用同一套说明文案，免得三处各写一份。</summary>
public class CorrectionPresenter : ITransientDependency
{
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IUserDisplayNameResolver _users;
    private readonly IEmployeeRepository _employees;

    public CorrectionPresenter(ITenantTimeZoneProvider tenantTimeZone, IUserDisplayNameResolver users, IEmployeeRepository employees)
    {
        _tenantTimeZone = tenantTimeZone; _users = users; _employees = employees;
    }

    public virtual async Task<List<CorrectionDto>> ToDtosAsync(IReadOnlyCollection<AttendanceCorrection> corrections, bool includeEmployee = true)
    {
        if (corrections.Count == 0) return new List<CorrectionDto>();
        var tz = await _tenantTimeZone.GetAsync();
        var userIds = corrections.SelectMany(c => new[] { c.CreatorId, c.RevokedBy }).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var names = await _users.ResolveAsync(userIds);
        var employees = includeEmployee
            ? (await _employees.GetListByIdsAsync(corrections.Select(c => c.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id)
            : new Dictionary<Guid, Employee>();

        return corrections.Select(c =>
        {
            var payload = c.ReadPayload();
            var dto = new CorrectionDto
            {
                Id = c.Id, EmployeeId = c.EmployeeId, Kind = c.Kind, DateFrom = c.DateFrom, DateTo = c.DateTo, Reason = c.Reason, Status = c.Status,
                RevokedReason = c.RevokedReason, RevokedAtUtc = c.RevokedAtUtc, RevokedBy = c.RevokedBy,
                RevokedByName = c.RevokedBy.HasValue ? names.GetValueOrDefault(c.RevokedBy.Value) : null,
                CreatorId = c.CreatorId, CreatorName = c.CreatorId.HasValue ? names.GetValueOrDefault(c.CreatorId.Value) : null, CreationTime = c.CreationTime,
                DerivedPunchId = c.DerivedPunchId, DerivedRequestId = c.DerivedRequestId,
                Detail = Describe(c.Kind, payload, tz),
                Attachments = c.Attachments.Select(a => new CorrectionAttachmentDto { Id = a.Id, FileName = a.FileName, ContentType = a.ContentType, SizeBytes = a.SizeBytes, Sha256 = a.Sha256 }).ToList()
            };
            if (employees.TryGetValue(c.EmployeeId, out var e)) { dto.EmployeeNo = e.EmployeeNo; dto.EmployeeName = e.Name; dto.WeComAccount = e.FindExternalId(ExternalIdProvider.WeCom); }
            switch (payload)
            {
                case AddPunchPayload p: dto.PunchAtLocal = LocalTime.ToLocal(p.PunchAtUtc, tz); dto.PunchKind = p.Kind; dto.CountAsMakeup = p.CountAsMakeup; dto.PunchSide = p.Side; break;
                case VoidPunchPayload p: dto.TargetPunchId = p.PunchId; dto.PunchAtLocal = LocalTime.ToLocal(p.PunchAtUtc, tz); break;
                case AddRequestPayload p: dto.RequestKind = p.Kind; dto.LeaveType = p.LeaveType; break;
                case ExcuseDayPayload p: dto.ExcusedFlags = p.ExcusedFlags; break;
            }
            return dto;
        }).ToList();
    }

    public static string Describe(CorrectionKind kind, CorrectionPayload payload, TimeZoneInfo tz) => payload switch
    {
        AddPunchPayload p => $"补{DescribePunchKind(p.Kind)}卡 {LocalTime.ToLocal(p.PunchAtUtc, tz):yyyy-MM-dd HH:mm}{(p.CountAsMakeup ? "" : "（不计补卡次数）")}",
        VoidPunchPayload p => $"作废打卡 {LocalTime.ToLocal(p.PunchAtUtc, tz):yyyy-MM-dd HH:mm}",
        AddRequestPayload p => $"补{DescribeRequestKind(p.Kind)}{(p.LeaveType.HasValue ? "（" + DescribeLeaveType(p.LeaveType.Value) + "）" : "")} {p.From:yyyy-MM-dd}~{p.To:yyyy-MM-dd} {p.StatedDuration.ToString("0.##", CultureInfo.InvariantCulture)}{(p.Unit == DurationUnit.Days ? "天" : "小时")}",
        ExcuseDayPayload p => $"豁免 {DescribeIssueFlags(p.ExcusedFlags)}",
        ConfirmPayload p => "确认无误：" + ConfirmPayload.Describe(p.Flags, p.LateMinutes, p.EarlyLeaveMinutes, p.AbsentMinutes),
        ConfirmSchedulePayload => "确认排班无误，按排班判定",
        LeaveDurationPayload p => $"假勤对比：以{(p.Side == LeaveDurationSide.Stated ? "企微" : "系统")}时长为准（企微 {p.StatedDuration.ToString("0.##", CultureInfo.InvariantCulture)}{(p.StatedUnit == DurationUnit.Days ? "天" : "小时")}）",
        ClerkDayPayload p => $"一线对账：以文员表为准（{p.Source} 记「{(p.Text.Length == 0 ? "空" : p.Text)}」{(p.Overtime > 0 ? $"，加班行 {p.Overtime.ToString("0.##", CultureInfo.InvariantCulture)} 小时" : "")}）{(p.WorkdayShiftId != null ? "，并给这天排上班" : "")}",
        KeepSystemPayload p => $"一线对账：以系统为准（{p.Source} 记「{(p.Text.Length == 0 ? "空" : p.Text)}」）",
        _ => kind.ToString()
    };

    public static string DescribeKind(CorrectionKind kind) => kind switch
    {
        CorrectionKind.AddPunch => "补打卡", CorrectionKind.VoidPunch => "作废打卡",
        CorrectionKind.AddRequest => "补假勤单", CorrectionKind.ExcuseDay => "判定日结果", CorrectionKind.Confirm => "确认无误", CorrectionKind.ConfirmSchedule => "确认排班", CorrectionKind.LeaveDuration => "假勤对比", CorrectionKind.ClerkDay => "以文员表为准", CorrectionKind.KeepSystem => "以系统为准", _ => kind.ToString()
    };

    public static string DescribeIssueFlags(AttendanceIssueFlags flags)
    {
        var parts = new List<string>();
        if (flags.HasFlag(AttendanceIssueFlags.Late)) parts.Add("迟到");
        if (flags.HasFlag(AttendanceIssueFlags.EarlyLeave)) parts.Add("早退");
        if (flags.HasFlag(AttendanceIssueFlags.MissingCheckIn)) parts.Add("缺进卡");
        if (flags.HasFlag(AttendanceIssueFlags.MissingCheckOut)) parts.Add("缺出卡");
        if (flags.HasFlag(AttendanceIssueFlags.Absent)) parts.Add("旷工");
        if (flags.HasFlag(AttendanceIssueFlags.ShiftMismatch)) parts.Add("班次与打卡不符");
        return parts.Count == 0 ? "无" : string.Join("/", parts);
    }

    private static string DescribePunchKind(PunchKind kind) => kind switch
    {
        PunchKind.Normal => "正常", PunchKind.Outing => "外出", _ => kind.ToString()
    };

    private static string DescribeRequestKind(RequestKind kind) => kind switch
    {
        RequestKind.Leave => "请假", RequestKind.Outing => "外出", RequestKind.BusinessTrip => "出差", _ => kind.ToString()
    };

    public static string DescribeLeaveType(LeaveType type) => type switch
    {
        LeaveType.Sick => "病假", LeaveType.Annual => "年假", LeaveType.Personal => "事假", LeaveType.Maternity => "产假",
        LeaveType.Paternity => "陪产假", LeaveType.Bereavement => "丧假", LeaveType.Marriage => "婚假", LeaveType.WorkInjury => "工伤假",
        LeaveType.CompensatoryTime => "调休假", LeaveType.CompanyAnnual => "公司年假", _ => "其他"
    };
}
