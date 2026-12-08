using Microsoft.AspNetCore.Identity;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;

namespace JcStack.AttendanceHost.Identity;

/// <summary>
/// 为每个租户建出只看、只导出弹性时长的 BP 角色。角色已存在时不动它，
/// 管理员事后调整过的授权不会被种子覆盖。
/// </summary>
public class BpRoleDataSeedContributor : IDataSeedContributor, ITransientDependency
{
    private readonly IdentityRoleManager _roleManager;
    private readonly IPermissionManager _permissionManager;
    private readonly IGuidGenerator _guidGenerator;
    private readonly ICurrentTenant _currentTenant;

    public BpRoleDataSeedContributor(
        IdentityRoleManager roleManager,
        IPermissionManager permissionManager,
        IGuidGenerator guidGenerator,
        ICurrentTenant currentTenant)
    {
        _roleManager = roleManager;
        _permissionManager = permissionManager;
        _guidGenerator = guidGenerator;
        _currentTenant = currentTenant;
    }

    [UnitOfWork]
    public virtual async Task SeedAsync(DataSeedContext context)
    {
        using (_currentTenant.Change(context.TenantId))
        {
            if (await _roleManager.FindByNameAsync(AttendanceHostConsts.BpRoleName) != null)
            {
                return;
            }

            var role = new IdentityRole(_guidGenerator.Create(), AttendanceHostConsts.BpRoleName, context.TenantId);
            (await _roleManager.CreateAsync(role)).CheckErrors();

            await _permissionManager.SetForRoleAsync(AttendanceHostConsts.BpRoleName, AttendancePermissions.FlexibleHours.Default, true);
            await _permissionManager.SetForRoleAsync(AttendanceHostConsts.BpRoleName, AttendancePermissions.FlexibleHours.Export, true);
        }
    }
}
