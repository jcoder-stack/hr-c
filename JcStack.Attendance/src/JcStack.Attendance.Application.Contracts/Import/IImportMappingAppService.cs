using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Import;

public interface IImportMappingAppService : IApplicationService
{
    Task<LeaveTypeMapDto> GetLeaveTypesAsync();
    Task UpdateLeaveTypesAsync(LeaveTypeMapDto input);
}
