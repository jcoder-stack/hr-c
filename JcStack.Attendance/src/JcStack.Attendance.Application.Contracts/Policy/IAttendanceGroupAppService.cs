using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Policy;

public interface IAttendanceGroupAppService : IApplicationService
{
    Task<AttendanceGroupDto> GetAsync(Guid id);
    Task<PagedResultDto<AttendanceGroupDto>> GetListAsync(GetAttendanceGroupListInput input);
    Task<AttendanceGroupDto> CreateAsync(CreateUpdateAttendanceGroupDto input);
    Task<AttendanceGroupDto> UpdateAsync(Guid id, CreateUpdateAttendanceGroupDto input);
    Task DeleteAsync(Guid id);
    Task<AttendanceGroupDto> ActivateAsync(Guid id);
    Task<AttendanceGroupDto> DeactivateAsync(Guid id);

    /// <summary>保存前的影响面：这次改动动了哪些影响判定的字段、会改写多少条未封账的已核算结果。
    /// 只算 <see cref="CreateUpdateAttendanceGroupDto.EffectiveFrom"/> 对应的那一版覆盖的日子，字段对比也以那天在用的一版为准。</summary>
    Task<ConfigChangeImpactDto> GetUpdateImpactAsync(Guid id, CreateUpdateAttendanceGroupDto input);

    /// <summary>读这一天在用的那一版规则。按覆盖的日子取而不要求恰好是生效日：没有生效日的第一版一旦有了后续版本就只能这样读到。
    /// <paramref name="date"/> 为空只在只有一版且没有生效日时可用。</summary>
    Task<AttendanceGroupDto> GetVersionAsync(Guid id, DateOnly? date);

    /// <summary>删除某一版：它覆盖的日子改由相邻的一版接管，不能有封账日；唯一的一版不能删。删除后重排、重算这些日子，返回没能入队重算的周期。
    /// <paramref name="undatedVersion"/> 为 true 且不给生效日，即删没有生效日的那一版（最早一版）。</summary>
    Task<ListResultDto<SkippedPeriodDto>> DeleteVersionAsync(Guid id, DateOnly? effectiveFrom, bool undatedVersion = false);
}
