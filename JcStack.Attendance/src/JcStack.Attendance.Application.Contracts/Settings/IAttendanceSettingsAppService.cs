using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settings;

public interface IAttendanceSettingsAppService : IApplicationService
{
    Task<AttendanceSettingsDto> GetAsync();
    Task UpdateAsync(AttendanceSettingsDto input);
}
