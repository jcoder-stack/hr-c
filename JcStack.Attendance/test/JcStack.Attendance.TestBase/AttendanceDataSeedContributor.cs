using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance;

public class AttendanceDataSeedContributor : IDataSeedContributor, ITransientDependency
{
    private readonly IGuidGenerator _guidGenerator;
    private readonly ICurrentTenant _currentTenant;
    private readonly IDepartmentRepository _departmentRepository;
    private readonly IEmployeeRepository _employeeRepository;

    public AttendanceDataSeedContributor(
        IGuidGenerator guidGenerator,
        ICurrentTenant currentTenant,
        IDepartmentRepository departmentRepository,
        IEmployeeRepository employeeRepository)
    {
        _guidGenerator = guidGenerator;
        _currentTenant = currentTenant;
        _departmentRepository = departmentRepository;
        _employeeRepository = employeeRepository;
    }

    public async Task SeedAsync(DataSeedContext context)
    {
        using (_currentTenant.Change(context?.TenantId))
        {
            if (await _departmentRepository.FindAsync(AttendanceTestData.DepartmentRootId) != null) return;

            await _departmentRepository.InsertAsync(new Department(AttendanceTestData.DepartmentRootId, "研发中心"), autoSave: true);
            await _departmentRepository.InsertAsync(new Department(AttendanceTestData.DepartmentChildId, "平台组", AttendanceTestData.DepartmentRootId), autoSave: true);

            var a = new Employee(AttendanceTestData.EmployeeAId, context?.TenantId, AttendanceTestData.EmployeeAName);
            a.SetDepartment(AttendanceTestData.DepartmentChildId, "平台组", _guidGenerator.Create);
            a.AddOrUpdateExternalId(_guidGenerator.Create(), ExternalIdProvider.WeCom, AttendanceTestData.EmployeeAWeComId);
            await _employeeRepository.InsertAsync(a, autoSave: true);

            var b = new Employee(AttendanceTestData.EmployeeBId, context?.TenantId, AttendanceTestData.EmployeeBName);
            b.SetDepartment(AttendanceTestData.DepartmentRootId, "研发中心", _guidGenerator.Create);
            await _employeeRepository.InsertAsync(b, autoSave: true);
        }
    }
}
