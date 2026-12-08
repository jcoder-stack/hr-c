using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Directory;

public interface IEmployeeAppService : IApplicationService
{
    Task<EmployeeDto> GetAsync(Guid id);
    Task<PagedResultDto<EmployeeDto>> GetListAsync(GetEmployeeListInput input);
    Task<EmployeeDto> UpdateAsync(Guid id, UpdateEmployeeDto input);

    /// <summary>人工调整计薪方式，覆盖花名册写入的值，下次导入花名册又会被覆盖；传空即未标记。要重新汇总周期才进月报，已封账月份不变。</summary>
    Task<EmployeeDto> SetPayTypeAsync(Guid id, SetEmployeePayTypeDto input);

    /// <summary>按给定离职日期试算会移除多少天排班、消掉多少天旷工，以及有多少天落在已封账周期不会变。只读。</summary>
    Task<TerminationPreviewDto> PreviewTerminationAsync(Guid id, DateOnly leaveDate);

    /// <summary>登记离职日期：写入离职日并把状态置为离职，随后重排、重算、刷新该员工的周期汇总。重复提交同一日期不做任何事。</summary>
    Task<EmployeeDto> TerminateAsync(Guid id, TerminateEmployeeDto input);

    /// <summary>登记返聘：入职日期改为返聘日期（须晚于离职日期），清掉离职日期并恢复在职，随后重排。</summary>
    Task<EmployeeDto> RehireAsync(Guid id, RehireEmployeeDto input);
}
