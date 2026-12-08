using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Calculation;

public interface IRecalculationAppService : IApplicationService
{
    Task<RecalculationRunDto> StartAsync(StartRecalculationInput input);
    Task<RecalculationRunDto> GetAsync(Guid id);
    Task<PagedResultDto<RecalculationRunDto>> GetListAsync(PagedResultRequestDto input);
    Task<RecalculationRunDto> AbandonAsync(Guid id, AbandonRecalculationInput input);
}
