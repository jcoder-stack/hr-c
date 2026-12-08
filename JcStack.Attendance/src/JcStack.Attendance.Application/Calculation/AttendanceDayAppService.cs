using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Authorize(AttendancePermissions.Calculation.Default)]
public class AttendanceDayAppService : AttendanceAppService, IAttendanceDayAppService
{
    private readonly IAttendanceDayRepository _days;
    public AttendanceDayAppService(IAttendanceDayRepository days) => _days = days;

    public virtual async Task<AttendanceDayDto> GetAsync(Guid id) => ObjectMapper.Map<AttendanceDay, AttendanceDayDto>(await _days.GetAsync(id));

    public virtual async Task<ListResultDto<AttendanceDayDto>> GetListAsync(GetAttendanceDayListInput input)
        => new(ObjectMapper.Map<List<AttendanceDay>, List<AttendanceDayDto>>(await _days.GetListAsync(input.EmployeeId, input.From, input.To)));
}
