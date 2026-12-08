using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace JcStack.Attendance.Settlement;

/// <summary>一线文员表折出的逐日加班分钟，供加班核对判断「文员与打卡一致即不用核对」。实现在应用层，那里才读得到导入的文员表。</summary>
public interface IClerkOvertimeSource
{
    /// <summary>范围内各人各天文员表折出的加班分钟；只含本组这天统计加班、且文员表认出了这个人的天。<paramref name="employeeIds"/> 为空即不限员工。</summary>
    Task<IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int>> GetMinutesAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to);
}
