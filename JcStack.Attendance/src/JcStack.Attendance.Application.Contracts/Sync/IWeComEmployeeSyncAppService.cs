using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Sync;

public interface IWeComEmployeeSyncAppService : IApplicationService
{
    /// <summary>某员工在某周期能否按人同步；被挡住时给出原因。</summary>
    Task<WeComEmployeeSyncStateDto> GetStateAsync(Guid employeeId, string code);

    /// <summary>在请求内同步某员工在某周期的打卡与审批，并发起重算。
    /// 给了 <paramref name="from"/> / <paramref name="to"/> 就只同步、只重算这几天，必须落在该周期可同步的范围内；都不给即整个范围。</summary>
    Task<WeComEmployeeSyncResultDto> SyncAsync(Guid employeeId, string code, DateOnly? from = null, DateOnly? to = null);
}
