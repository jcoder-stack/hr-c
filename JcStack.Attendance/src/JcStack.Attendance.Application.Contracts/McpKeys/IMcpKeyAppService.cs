using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.McpKeys;

public interface IMcpKeyAppService : IApplicationService
{
    Task<MyMcpKeyListDto> GetMyListAsync();
    Task<CreatedMcpKeyDto> CreateAsync(CreateMcpKeyDto input);
    Task RevokeAsync(Guid id);

    /// <summary>只能删已撤销或已过期的密钥；软删除，审计记录里的密钥 Id 仍能对上这一行。</summary>
    Task DeleteAsync(Guid id);
    Task<PagedResultDto<McpKeyDto>> GetListAsync(GetMcpKeyListInput input);
}
