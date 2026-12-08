using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

public interface IPeriodSummaryAppService : IApplicationService
{
    Task<EmployeePeriodSummaryListResultDto> GetListAsync(string code, GetPeriodSummaryListInput input);
    Task<EmployeePeriodViewDto> GetEmployeeAsync(string code, Guid employeeId);
    /// <summary>这个人这个周期的企微打卡导出原文；此功能上线前导入的月份没有，重新导入打卡文件后才有。</summary>
    Task<EmployeeWeComRecordsDto> GetEmployeeWeComRecordsAsync(string code, Guid employeeId);
    /// <summary>周期内逐人逐日的核算事实；翻页单位是员工，totalCount 是人数。</summary>
    Task<PagedResultDto<PeriodDayFactDto>> GetDayFactsAsync(string code, GetPeriodDayFactsInput input);
}
