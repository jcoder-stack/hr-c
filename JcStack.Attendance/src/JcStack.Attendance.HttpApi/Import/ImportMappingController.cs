using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;

namespace JcStack.Attendance.Import;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/import-mappings")]
public class ImportMappingController : AttendanceController, IImportMappingAppService
{
    private readonly IImportMappingAppService _service;
    public ImportMappingController(IImportMappingAppService service) => _service = service;

    [HttpGet("leave-types")]
    public Task<LeaveTypeMapDto> GetLeaveTypesAsync() => _service.GetLeaveTypesAsync();

    [HttpPut("leave-types")]
    public Task UpdateLeaveTypesAsync(LeaveTypeMapDto input) => _service.UpdateLeaveTypesAsync(input);
}
