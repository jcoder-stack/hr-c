using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Calculation;

public interface IAttendanceDayAppService : IApplicationService
{
    Task<AttendanceDayDto> GetAsync(Guid id);
    Task<ListResultDto<AttendanceDayDto>> GetListAsync(GetAttendanceDayListInput input);
}
