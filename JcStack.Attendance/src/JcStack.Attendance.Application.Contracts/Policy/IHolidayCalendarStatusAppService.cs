using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Policy;

public interface IHolidayCalendarStatusAppService : IApplicationService
{
    /// <summary>只读缓存与本租户日历，不对外请求数据源。</summary>
    Task<NextYearCalendarStatusDto> GetNextYearStatusAsync();
}
