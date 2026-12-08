using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

public interface IAdjustedRequestAppService : IApplicationService
{
    Task<AdjustedRequestListResultDto> GetListAsync(string code, GetAdjustedRequestsInput input);
}
