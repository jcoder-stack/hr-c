using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Schedule;

public interface IEmployeeAssignmentAppService : IApplicationService
{
    Task<EmployeeAssignmentDto> GetAsync(Guid id);
    Task<PagedResultDto<EmployeeAssignmentDto>> GetListAsync(GetEmployeeAssignmentListInput input);
    Task<EmployeeAssignmentDto> CreateAsync(CreateEmployeeAssignmentDto input);
    Task<ListResultDto<EmployeeAssignmentDto>> CreateBatchAsync(BatchCreateEmployeeAssignmentsDto input);
    /// <summary>算出这一批分配会碰到谁、改动哪些已有分配，不落库。</summary>
    Task<BatchAssignmentPlanDto> PreviewBatchAsync(BatchCreateEmployeeAssignmentsDto input);
    /// <summary>按场景找需要处理的人；ExpiringSoon 必须给出 ExpiringWithinDays，否则抛 AbpValidationException。</summary>
    Task<ListResultDto<AssignmentScenarioItemDto>> GetScenarioListAsync(GetAssignmentScenarioListInput input);
    Task<EmployeeAssignmentDto> UpdateAsync(Guid id, UpdateEmployeeAssignmentDto input);
    Task DeleteAsync(Guid id);
}
