using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Schedule;

public interface IScheduleAnomalyAppService : IApplicationService
{
    Task<ScheduleAnomalySummaryDto> GetSummaryAsync(string code);
    Task<PagedResultDto<ScheduleAnomalyPersonDto>> GetPeopleAsync(string code, GetScheduleAnomalyPeopleInput input);
    Task<IRemoteStreamContent> ExportAsync(string code);
    /// <summary>本周期到今天有「没排班有打卡」的日子，升序。</summary>
    Task<ListResultDto<OffScheduleDateDto>> GetOffScheduleDatesAsync(string code);
    Task<PagedResultDto<OffScheduleDayRowDto>> GetOffScheduleDayAsync(string code, GetOffScheduleDayInput input);
    /// <returns>写入的核对记录条数。</returns>
    Task<int> MarkOffScheduleReviewedAsync(string code, MarkOffScheduleReviewedInput input);
    Task RevokeOffScheduleReviewAsync(string code, Guid employeeId, DateOnly date);
}
