using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/wecom-accounts")]
public class WeComAccountController : AttendanceController, IWeComAccountAppService
{
    private readonly IWeComAccountAppService _service;

    public WeComAccountController(IWeComAccountAppService service) => _service = service;

    [HttpGet]
    public Task<PagedResultDto<UnboundAccountDto>> GetListAsync([FromQuery] GetUnboundAccountListInput input) => _service.GetListAsync(input);

    // 账号可能含点号：它总在路径中段、后面跟着固定的动作段，不会被当成末段的文件扩展名
    [HttpGet("{account}/bind-preview")]
    public Task<BindAccountPreviewDto> PreviewBindAsync(string account, [FromQuery] Guid employeeId) => _service.PreviewBindAsync(account, employeeId);

    [HttpPost("{account}/bind")]
    public Task<BindAccountResultDto> BindAsync(string account, BindAccountInput input) => _service.BindAsync(account, input);

    [HttpPost("{account}/ignore")]
    public Task IgnoreAsync(string account) => _service.IgnoreAsync(account);

    [HttpPost("by-employee/{employeeId}/unbind")]
    public Task<UnbindAccountResultDto> UnbindAsync(Guid employeeId) => _service.UnbindAsync(employeeId);
}
