using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Punch;

public interface IPunchRecordAppService : IApplicationService
{
    Task<PagedResultDto<PunchRecordDto>> GetListAsync(GetPunchListInput input);

    /// <summary>逐人逐日列出没排上班却打了卡的人；日期个数不在 1 到上限之间抛 AbpValidationException。</summary>
    Task<ListResultDto<UnscheduledPunchDayDto>> GetUnscheduledListAsync(GetUnscheduledPunchesInput input);
}
