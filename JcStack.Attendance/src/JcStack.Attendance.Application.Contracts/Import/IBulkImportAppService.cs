using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Import;

public interface IBulkImportAppService : IApplicationService
{
    Task<BulkImportTaskDto> CreateAsync(CreateBulkImportInput input);
    Task<BulkImportTaskDto> GetAsync(Guid id);
    Task<PagedResultDto<BulkImportTaskSummaryDto>> GetListAsync(PagedResultRequestDto input);
    Task<BulkImportTaskDto?> GetActiveAsync();
    Task<BulkImportTaskDto> UpdateOptionsAsync(Guid id, UpdateBulkImportOptionsInput input);
    Task<BulkImportTaskDto> UpdateItemAsync(Guid id, Guid itemId, UpdateBulkImportItemInput input);
    Task<BulkImportTaskDto> StartAsync(Guid id);
    Task<BulkImportTaskDto> DiscardAsync(Guid id);
}
