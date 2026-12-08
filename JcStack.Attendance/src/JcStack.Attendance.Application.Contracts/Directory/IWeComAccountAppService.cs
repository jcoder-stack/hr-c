using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Directory;

/// <summary>待绑定企微账号：导入时遇到但还没能落到具体员工的账号，HR 在这里绑定、忽略，或给已绑定员工解绑。</summary>
public interface IWeComAccountAppService : IApplicationService
{
    Task<PagedResultDto<UnboundAccountDto>> GetListAsync(GetUnboundAccountListInput input);

    /// <summary>绑定前的只读预览：这个账号暂存了哪些数据、绑给这名员工会不会被拒绝。不写库。</summary>
    Task<BindAccountPreviewDto> PreviewBindAsync(string account, Guid employeeId);

    /// <summary>绑定账号到员工，并把该账号暂存的行补入各自原批次。</summary>
    Task<BindAccountResultDto> BindAsync(string account, BindAccountInput input);

    /// <summary>忽略这个账号：不再提示 HR 处理，其暂存行一并丢弃。</summary>
    Task IgnoreAsync(string account);

    /// <summary>解绑该员工当前的企微账号，账号回到待处理清单。</summary>
    Task<UnbindAccountResultDto> UnbindAsync(Guid employeeId);
}
