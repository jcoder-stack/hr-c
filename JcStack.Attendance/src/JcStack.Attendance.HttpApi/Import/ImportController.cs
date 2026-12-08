using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Content;

namespace JcStack.Attendance.Import;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/imports")]
public class ImportController : AttendanceController, IImportAppService
{
    private readonly IImportAppService _service;

    public ImportController(IImportAppService service) => _service = service;

    [HttpPost]
    [Consumes("multipart/form-data")]
    public Task<ImportBatchDto> ImportAsync([FromForm] ImportFileInput input) => _service.ImportAsync(input);

    [HttpGet("{id}")]
    public Task<ImportBatchDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<ImportBatchDto>> GetListAsync([FromQuery] GetImportBatchListInput input) => _service.GetListAsync(input);

    [HttpPost("{id}/rollback")]
    public Task<ImportBatchDto> RollbackAsync(Guid id) => _service.RollbackAsync(id);

    [HttpGet("formats")]
    public Task<ImportFormatsDto> GetFormatsAsync() => _service.GetFormatsAsync();

    [HttpGet("templates/{kind}")]
    public Task<IRemoteStreamContent> GetTemplateAsync(ImportKind kind) => _service.GetTemplateAsync(kind);
}
