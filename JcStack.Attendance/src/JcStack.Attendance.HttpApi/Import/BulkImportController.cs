using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Import;

[Area(AttendanceRemoteServiceConsts.ModuleName)]
[RemoteService(Name = AttendanceRemoteServiceConsts.RemoteServiceName)]
[Route("api/attendance/bulk-imports")]
public class BulkImportController : AttendanceController, IBulkImportAppService
{
    private readonly IBulkImportAppService _service;

    public BulkImportController(IBulkImportAppService service) => _service = service;

    // Kestrel 默认只收 30,000,000 字节的请求体，低于批量导入的合计上限；多留 1 MB 给 multipart 边界与表单字段
    private const long MaxRequestBytes = AttendanceConsts.MaxBulkImportBytes + 1024 * 1024;

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public Task<BulkImportTaskDto> CreateAsync([FromForm] CreateBulkImportInput input) => _service.CreateAsync(input);

    [HttpGet("{id}")]
    public Task<BulkImportTaskDto> GetAsync(Guid id) => _service.GetAsync(id);

    [HttpGet]
    public Task<PagedResultDto<BulkImportTaskSummaryDto>> GetListAsync([FromQuery] PagedResultRequestDto input) => _service.GetListAsync(input);

    [HttpGet("active")]
    public Task<BulkImportTaskDto?> GetActiveAsync() => _service.GetActiveAsync();

    [HttpPut("{id}/options")]
    public Task<BulkImportTaskDto> UpdateOptionsAsync(Guid id, UpdateBulkImportOptionsInput input) => _service.UpdateOptionsAsync(id, input);

    [HttpPut("{id}/items/{itemId}")]
    public Task<BulkImportTaskDto> UpdateItemAsync(Guid id, Guid itemId, UpdateBulkImportItemInput input) => _service.UpdateItemAsync(id, itemId, input);

    [HttpPost("{id}/start")]
    public Task<BulkImportTaskDto> StartAsync(Guid id) => _service.StartAsync(id);

    [HttpPost("{id}/discard")]
    public Task<BulkImportTaskDto> DiscardAsync(Guid id) => _service.DiscardAsync(id);
}
