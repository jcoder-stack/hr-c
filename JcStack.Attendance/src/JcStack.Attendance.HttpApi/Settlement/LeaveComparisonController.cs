using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/periods")]
public class LeaveComparisonController : AttendanceController, ILeaveComparisonAppService
{
    private readonly ILeaveComparisonAppService _service;
    public LeaveComparisonController(ILeaveComparisonAppService service) => _service = service;

    [HttpGet("{code}/leave-comparisons")] public Task<LeaveComparisonListResultDto> GetListAsync(string code, [FromQuery] GetLeaveComparisonsInput input) => _service.GetListAsync(code, input);
    [HttpPost("{code}/leave-comparisons/{leaveRequestId}/decide")] public Task DecideAsync(string code, Guid leaveRequestId, DecideLeaveComparisonInput input) => _service.DecideAsync(code, leaveRequestId, input);
    [HttpPost("{code}/leave-comparisons/{leaveRequestId}/revoke")] public Task RevokeAsync(string code, Guid leaveRequestId) => _service.RevokeAsync(code, leaveRequestId);
}
