using System;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

public interface IPeriodAppService : IApplicationService
{
    Task<ListResultDto<PeriodDto>> GetListAsync(DateOnly? from, DateOnly? to);
    Task<PeriodWorkbenchDto> GetAsync(string code);
    Task<PeriodCloseReadinessDto> GetCloseReadinessAsync(string code);
    Task<SummarizeResultDto> SummarizeAsync(string code);
    Task<SummarizeResultDto> CloseAsync(string code);
    Task<PeriodDto> ReopenAsync(string code, ReopenPeriodInput input);
    Task<RecalculationRunDto> RecalculateAsync(string code, RecalculatePeriodInput input);
    Task InspectAsync(string code);
    Task<SetupIssueListDto> GetSetupIssuesAsync(string code, GetSetupIssueListInput input);
}
