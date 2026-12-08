using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

public interface IAttendanceStatisticsAppService : IApplicationService
{
    Task<AttendanceStatisticsDto> GetAsync(GetAttendanceStatisticsInput input);
    Task<IRemoteStreamContent> ExportAsync(GetAttendanceStatisticsInput input);
}
