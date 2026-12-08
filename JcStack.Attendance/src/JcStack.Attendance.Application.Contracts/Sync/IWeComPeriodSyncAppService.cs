using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Sync;

public interface IWeComPeriodSyncAppService : IApplicationService
{
    /// <summary>某周期能否整期同步、同步范围，以及是否有同步在进行与最近一次运行的结果。</summary>
    Task<WeComPeriodSyncStateDto> GetStateAsync(string code);

    /// <summary>把整期同步排进后台队列并立刻返回；同一时间只允许一次同步。</summary>
    Task<WeComPeriodSyncStateDto> StartAsync(string code);
}
