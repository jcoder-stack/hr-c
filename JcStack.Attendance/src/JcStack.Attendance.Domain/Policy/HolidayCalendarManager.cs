using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Policy;

public class HolidayCalendarManager : DomainService
{
    private readonly IHolidayCalendarRepository _holidayCalendarRepository;

    public HolidayCalendarManager(IHolidayCalendarRepository holidayCalendarRepository) => _holidayCalendarRepository = holidayCalendarRepository;

    public virtual async Task EnsureUniqueAsync(HolidayCalendar calendar)
    {
        if (!calendar.IsActive)
            return;

        var other = await _holidayCalendarRepository.FindActiveAsync(calendar.Code, calendar.Year, includeDetails: false);
        if (other != null && other.Id != calendar.Id)
            throw new BusinessException(AttendanceErrorCodes.HolidayCalendarCodeYearAlreadyExists).WithData("Code", calendar.Code).WithData("Year", calendar.Year);
    }

    /// <summary>每年只能有一本默认日历：设新默认时把同年其他带默认标记的日历都取消，含停用的——
    /// 停用后仍标默认的存量数据会撞上不看启用状态的唯一索引。</summary>
    public virtual async Task SetDefaultAsync(HolidayCalendar calendar)
    {
        if (!calendar.IsActive)
            throw new BusinessException(AttendanceErrorCodes.HolidayCalendarInactive).WithData("Code", calendar.Code).WithData("Year", calendar.Year);

        foreach (var other in await _holidayCalendarRepository.GetDefaultListAsync(calendar.Year))
        {
            if (other.Id == calendar.Id) continue;
            other.SetDefault(false);
            // 先落库：同一次保存里两条 UPDATE 的先后不保证，新默认先写会撞唯一索引
            await _holidayCalendarRepository.UpdateAsync(other, autoSave: true);
        }
        calendar.SetDefault(true);
    }
}
