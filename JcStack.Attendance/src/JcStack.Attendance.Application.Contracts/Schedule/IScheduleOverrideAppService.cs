using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Schedule;

public interface IScheduleOverrideAppService : IApplicationService
{
    Task<PagedResultDto<ScheduleOverrideDto>> GetListAsync(GetScheduleOverrideListInput input);
    Task<ListResultDto<ScheduleOverrideDto>> CreateBatchAsync(BatchScheduleOverrideDto input);
    /// <summary>与 <see cref="CreateBatchAsync"/> 同样的入参与校验，只报出逐人逐日会怎么变，不写入。</summary>
    Task<ScheduleOverridePlanDto> PreviewBatchAsync(BatchScheduleOverrideDto input);
    /// <summary>调班：上班日写上班、休息日写休息（不算出勤），两天一起重排；两天须都在职、且一天原本上班一天原本不上班（按当前配置现算，不依赖排班行是否已生成）；任一天在已封账周期内或上班日解析不出班次也整笔拒绝。</summary>
    Task<ListResultDto<ScheduleOverrideDto>> SwapAsync(SwapScheduleDaysDto input);
    Task DeleteAsync(Guid id);
    Task DeleteRangeAsync(ScheduleOverrideScope scope, Guid targetId, DateOnly from, DateOnly to);
}
