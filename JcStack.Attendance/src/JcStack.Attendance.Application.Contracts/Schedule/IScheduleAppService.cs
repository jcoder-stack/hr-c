using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Schedule;

public interface IScheduleAppService : IApplicationService
{
    Task<GenerateScheduleResultDto> GenerateAsync(GenerateScheduleInput input);
    Task<ListResultDto<EmployeeDayScheduleDto>> GetListAsync(GetScheduleListInput input);
    Task<ListResultDto<EmployeeDayScheduleDto>> GetGroupListAsync(GetGroupScheduleInput input);
    Task<RosterDto> GetRosterAsync(GetRosterInput input);

    // 超出物化地平线时即时计算，不落库
    Task<EmployeeDayScheduleDto?> ResolveAsync(Guid employeeId, DateOnly date);
}
