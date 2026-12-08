using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;
using Volo.Abp.Users;

namespace JcStack.Attendance.Directory;

public class EmployeeManager : DomainService
{
    private readonly IEmployeeRepository _employeeRepository;

    public EmployeeManager(IEmployeeRepository employeeRepository) => _employeeRepository = employeeRepository;

    protected ICurrentUser CurrentUser => LazyServiceProvider.LazyGetRequiredService<ICurrentUser>();

    /// <summary>带账号建档只发生在企微导出（通讯录、离职记录）建人时：账号就是导出里那一行的主键，不是谁手工绑的，记为 Legacy。</summary>
    public virtual async Task<Employee> CreateAsync(Guid? tenantId, string name, ExternalIdProvider? provider = null, string? externalValue = null)
    {
        name = name.Trim();
        // 同名即同一人：系统里有了同名的人还再建一个，之后按姓名就再也认不出谁是谁
        if (await _employeeRepository.NameExistsAsync(name))
            throw new BusinessException(AttendanceErrorCodes.EmployeeNameDuplicate).WithData("Name", name);
        var employee = new Employee(GuidGenerator.Create(), tenantId, name);
        if (provider.HasValue && !string.IsNullOrWhiteSpace(externalValue))
            await SetExternalIdAsync(employee, provider.Value, externalValue, ExternalIdBindingSource.Legacy);
        return employee;
    }

    /// <summary>账号不变时保留原有绑定记录：外部系统的普通保存会把员工现有账号原样传回来，
    /// 若照样走一遍新增流程，会把 AutoByName / Legacy 的绑定来源、绑定人、绑定时间全部覆盖成这次保存的 Manual。</summary>
    public virtual async Task SetExternalIdAsync(Employee employee, ExternalIdProvider provider, string value,
        ExternalIdBindingSource source = ExternalIdBindingSource.Manual, string? matchedName = null)
    {
        // 企微把带空格的账号当成不存在（301023），存进来会让在职的人被标离职
        value = Check.NotNullOrWhiteSpace(value, nameof(value)).Trim();
        if (employee.FindExternalId(provider) == value) return;

        var other = await _employeeRepository.FindByExternalIdAsync(provider, value, includeDetails: false);
        if (other != null && other.Id != employee.Id)
            throw new BusinessException(AttendanceErrorCodes.EmployeeExternalIdAlreadyExists).WithData("Provider", provider).WithData("Value", value);
        employee.AddOrUpdateExternalId(GuidGenerator.Create(), provider, value, source, matchedName, Clock.Now, CurrentUser.Id);
    }

    public virtual async Task SetEmployeeNoAsync(Employee employee, string? employeeNo)
    {
        if (!string.IsNullOrWhiteSpace(employeeNo))
        {
            var other = await _employeeRepository.FindByEmployeeNoAsync(employeeNo, includeDetails: false);
            if (other != null && other.Id != employee.Id)
                throw new BusinessException(AttendanceErrorCodes.EmployeeNoAlreadyExists).WithData("EmployeeNo", employeeNo);
        }
        employee.SetEmployeeNo(employeeNo);
    }
}
