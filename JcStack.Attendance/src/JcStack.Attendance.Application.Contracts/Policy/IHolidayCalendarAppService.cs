using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Policy;

public interface IHolidayCalendarAppService : IApplicationService
{
    Task<HolidayCalendarDto> GetAsync(Guid id);
    Task<PagedResultDto<HolidayCalendarDto>> GetListAsync(GetHolidayCalendarListInput input);
    Task<HolidayCalendarDto> CreateAsync(CreateUpdateHolidayCalendarDto input);
    Task<HolidayCalendarDto> UpdateAsync(Guid id, CreateUpdateHolidayCalendarDto input);
    Task DeleteAsync(Guid id);
    Task<HolidayCalendarDto> ReplaceEntriesAsync(Guid id, ReplaceHolidayEntriesDto input);
    /// <summary>按 <paramref name="input"/> 替换条目会改写多少已核算、未封账的日结果；条目类型没变时为空。</summary>
    Task<ConfigChangeImpactDto> GetReplaceEntriesImpactAsync(Guid id, ReplaceHolidayEntriesDto input);
    Task<HolidayCalendarDto> SetDefaultAsync(Guid id);
}
