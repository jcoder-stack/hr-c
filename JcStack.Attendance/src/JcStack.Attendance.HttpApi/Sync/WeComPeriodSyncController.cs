using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/wecom-sync")]
public class WeComPeriodSyncController : AttendanceController, IWeComPeriodSyncAppService
{
    private readonly IWeComPeriodSyncAppService _service;

    public WeComPeriodSyncController(IWeComPeriodSyncAppService service) => _service = service;

    [HttpGet("periods/{code}/state")]
    public Task<WeComPeriodSyncStateDto> GetStateAsync(string code) => _service.GetStateAsync(code);

    // 请求级工作单元由控制器 action 的特性决定；排队前要读写多次并持锁，不能让外层事务占着连接
    [UnitOfWork(IsDisabled = true)]
    [HttpPost("periods/{code}")]
    public Task<WeComPeriodSyncStateDto> StartAsync(string code) => _service.StartAsync(code);
}
