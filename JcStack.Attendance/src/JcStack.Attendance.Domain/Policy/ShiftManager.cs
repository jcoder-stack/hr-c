using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Policy;

public class ShiftManager : DomainService
{
    private readonly IShiftRepository _shiftRepository;
    private readonly IAttendanceGroupRepository _groupRepository;

    public ShiftManager(IShiftRepository shiftRepository, IAttendanceGroupRepository groupRepository)
    {
        _shiftRepository = shiftRepository;
        _groupRepository = groupRepository;
    }

    public virtual async Task EnsureCodeUniqueAsync(Shift shift)
    {
        var other = await _shiftRepository.FindByCodeAsync(shift.Code, includeDetails: false);
        if (other != null && other.Id != shift.Id)
            throw new BusinessException(AttendanceErrorCodes.ShiftCodeAlreadyExists).WithData("Code", shift.Code);
    }

    /// <summary>给新班次挑当前用得最少的颜色，并列取序号小的：颜色是为了在排班表里区分班次，尽量不撞色。</summary>
    public virtual async Task AssignColorAsync(Shift shift)
    {
        var used = (await _shiftRepository.GetColorIndexesAsync())
            .Where(i => i is >= 1 and <= AttendanceConsts.ShiftColorCount)
            .GroupBy(i => i).ToDictionary(g => g.Key, g => g.Count());
        var least = Enumerable.Range(1, AttendanceConsts.ShiftColorCount).MinBy(i => used.GetValueOrDefault(i));
        shift.SetColor(least);
    }

    /// <summary>清掉加班起算时刻会让已开启统计加班的考勤组无从起算，与开启时的校验对称。</summary>
    public virtual Task EnsureOvertimeStartTimeKeptAsync(Shift shift)
        => EnsureOvertimeStartTimeKeptAsync(shift, shift.OvertimeStartTime);

    /// <summary>对将要保存的某一版规则做同样的检查。</summary>
    public virtual async Task EnsureOvertimeStartTimeKeptAsync(Shift shift, TimeSpan? overtimeStartTime)
    {
        if (overtimeStartTime != null)
            return;

        var groups = await _groupRepository.GetListReferencingShiftAsync(shift.Id);
        // 任一版本开了加班都要拦：旧版本覆盖的日子重算时同样要用加班起算时刻
        if (groups.Any(g => g.Timeline().Any(v => v.Rules.OvertimeEnabled)))
            throw new BusinessException(AttendanceErrorCodes.OvertimeStartTimeMissing).WithData("ShiftCode", shift.Code);
    }
}
