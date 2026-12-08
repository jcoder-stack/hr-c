using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance")]
public class DepartmentSheetController : AttendanceController, IDepartmentSheetAppService
{
    private readonly IDepartmentSheetAppService _service;
    public DepartmentSheetController(IDepartmentSheetAppService service) => _service = service;

    [HttpGet("periods/{code}/department-sheets")]
    public Task<DepartmentSheetSetupDto> GetSetupAsync(string code) => _service.GetSetupAsync(code);

    [HttpPost("department-sheets")]
    public Task<DepartmentSheetDto> CreateAsync(CreateUpdateDepartmentSheetDto input) => _service.CreateAsync(input);

    [HttpPut("department-sheets/{id}")]
    public Task<DepartmentSheetDto> UpdateAsync(Guid id, CreateUpdateDepartmentSheetDto input) => _service.UpdateAsync(id, input);

    [HttpDelete("department-sheets/{id}")]
    public Task DeleteAsync(Guid id) => _service.DeleteAsync(id);

    [HttpPut("periods/{code}/department-sheets/sources")]
    public Task<DepartmentSheetSetupDto> AssignAsync(string code, AssignDepartmentSheetSourcesInput input) => _service.AssignAsync(code, input);

    [HttpGet("periods/{code}/department-sheets/export")]
    public Task<IRemoteStreamContent> ExportAsync(string code, [FromQuery] ExportDepartmentSheetsInput input) => _service.ExportAsync(code, input);
}
