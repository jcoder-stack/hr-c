using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Sync;

public interface IWeComSyncAppService : IApplicationService
{
    Task<WeComSyncSettingsDto> GetSettingsAsync();
    Task UpdateSettingsAsync(UpdateWeComSyncSettingsInput input);

    /// <summary>用已保存的设置试连企微（只读）。</summary>
    Task<WeComConnectionTestResultDto> TestConnectionAsync();

    Task<WeComSyncStatusDto> GetStatusAsync();

    /// <summary>从四类单据最近提交的几张里列出文本 / 单选控件，供配置审批单字段映射（只读）。</summary>
    Task<WeComApprovalControlsDto> GetApprovalControlsAsync();
}
