using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Calculation;

public interface IIssueAppService : IApplicationService
{
    Task<PagedResultDto<IssueDto>> GetListAsync(GetIssueListInput input);
    /// <summary>按人聚合的异常清单，一行一个人，未复核多的在前。</summary>
    Task<PagedResultDto<EmployeeIssueSummaryDto>> GetByEmployeeAsync(GetEmployeeIssueListInput input);
}
