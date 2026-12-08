using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Policy;

public class AttendanceGroupManager : DomainService
{
    private readonly IAttendanceGroupRepository _attendanceGroupRepository;
    private readonly IShiftRepository _shiftRepository;
    private readonly IHolidayCalendarRepository _holidayCalendarRepository;

    public AttendanceGroupManager(IAttendanceGroupRepository attendanceGroupRepository, IShiftRepository shiftRepository, IHolidayCalendarRepository holidayCalendarRepository)
    {
        _attendanceGroupRepository = attendanceGroupRepository;
        _shiftRepository = shiftRepository;
        _holidayCalendarRepository = holidayCalendarRepository;
    }

    public virtual async Task EnsureCodeUniqueAsync(AttendanceGroup group)
    {
        var other = await _attendanceGroupRepository.FindByCodeAsync(group.Code, includeDetails: false);
        if (other != null && other.Id != group.Id)
            throw new BusinessException(AttendanceErrorCodes.AttendanceGroupCodeAlreadyExists).WithData("Code", group.Code);
    }

    public virtual async Task EnsureShiftsExistAsync(WorkPattern pattern, ShiftMatch? shiftMatch = null)
    {
        var ids = pattern.ReferencedShiftIds.Concat(shiftMatch?.Candidates.Select(c => c.ShiftId) ?? Enumerable.Empty<Guid>()).ToHashSet();
        if (ids.Count == 0)
            return;

        var shifts = await _shiftRepository.GetListByIdsAsync(ids);
        if (shifts.Count != ids.Count)
            throw new BusinessException(AttendanceErrorCodes.ShiftNotFound);

        // 自由打卡班没有固定上班时刻，无从按首次打卡时刻区分
        if (shiftMatch != null && shifts.Any(s => s.Type == ShiftType.Free && shiftMatch.Candidates.Any(c => c.ShiftId == s.Id)))
            throw new BusinessException(AttendanceErrorCodes.ShiftMatchInvalid).WithData("Reason", "FreeShiftCandidate");
    }

    /// <summary>开启统计加班时，排班会用到的每个班次都得配了加班起算时刻，否则该班次的加班无从起算。</summary>
    public virtual Task EnsureOvertimeReadyAsync(AttendanceGroup group)
        => EnsureOvertimeReadyAsync(group.OvertimeEnabled, group.WorkPattern);

    /// <inheritdoc cref="EnsureOvertimeReadyAsync(AttendanceGroup)"/>
    public virtual Task EnsureOvertimeReadyAsync(AttendanceGroupRules rules)
        => EnsureOvertimeReadyAsync(rules.OvertimeEnabled, rules.WorkPattern);

    private async Task EnsureOvertimeReadyAsync(bool overtimeEnabled, WorkPattern pattern)
    {
        if (!overtimeEnabled)
            return;

        var ids = pattern.ReferencedShiftIds;
        if (ids.Count == 0)
            return;

        var shifts = await _shiftRepository.GetListByIdsAsync(ids);
        var missing = shifts.FirstOrDefault(s => s.OvertimeStartTime == null);
        if (missing != null)
            throw new BusinessException(AttendanceErrorCodes.OvertimeStartTimeMissing).WithData("ShiftCode", missing.Code);
    }

    public virtual async Task EnsureHolidayCalendarExistsAsync(string? code)
    {
        if (string.IsNullOrEmpty(code))
            return;

        // 考勤组跨年生效而日历按年建，这里只验编码存在活动日历；哪一年缺日历由排班巡检报
        if (!await _holidayCalendarRepository.ExistsActiveByCodeAsync(code))
            throw new BusinessException(AttendanceErrorCodes.HolidayCalendarNotFound).WithData("Code", code);
    }
}
