using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Policy;

public interface IStatutoryHolidayAppService : IApplicationService
{
    Task<StatutoryHolidayYearDto> GetAsync(int year);
    Task<StatutoryHolidayYearDto> RefreshAsync(int year);
}
