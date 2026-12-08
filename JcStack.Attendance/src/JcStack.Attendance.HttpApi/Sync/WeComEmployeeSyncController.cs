using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/wecom-sync")]
public class WeComEmployeeSyncController : AttendanceController, IWeComEmployeeSyncAppService
{
    private readonly IWeComEmployeeSyncAppService _service;

    public WeComEmployeeSyncController(IWeComEmployeeSyncAppService service) => _service = service;

    [HttpGet("employees/{employeeId}/periods/{code}/state")]
    public Task<WeComEmployeeSyncStateDto> GetStateAsync(Guid employeeId, string code) => _service.GetStateAsync(employeeId, code);

    // 请求级工作单元由控制器 action 的特性决定；同步要发企微请求，不能让外层事务占着连接
    [UnitOfWork(IsDisabled = true)]
    [HttpPost("employees/{employeeId}/periods/{code}")]
    public Task<WeComEmployeeSyncResultDto> SyncAsync(Guid employeeId, string code, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null)
        => _service.SyncAsync(employeeId, code, from, to);
}
