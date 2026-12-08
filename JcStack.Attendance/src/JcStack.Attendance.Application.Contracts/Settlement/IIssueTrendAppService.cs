using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

public interface IIssueTrendAppService : IApplicationService
{
    Task<IssueTrendDto> GetAsync(string code);
}
