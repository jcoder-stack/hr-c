using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.McpKeys;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/mcp-keys")]
public class McpKeyController : AttendanceController, IMcpKeyAppService
{
    private readonly IMcpKeyAppService _service;

    public McpKeyController(IMcpKeyAppService service) => _service = service;

    [HttpGet("mine")]
    public Task<MyMcpKeyListDto> GetMyListAsync() => _service.GetMyListAsync();

    [HttpPost]
    public Task<CreatedMcpKeyDto> CreateAsync(CreateMcpKeyDto input) => _service.CreateAsync(input);

    [HttpPost("{id}/revoke")]
    public Task RevokeAsync(Guid id) => _service.RevokeAsync(id);

    [HttpDelete("{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpGet]
    public Task<PagedResultDto<McpKeyDto>> GetListAsync([FromQuery] GetMcpKeyListInput input) => _service.GetListAsync(input);
}
