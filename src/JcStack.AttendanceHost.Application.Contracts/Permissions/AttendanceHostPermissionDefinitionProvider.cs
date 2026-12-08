using JcStack.AttendanceHost.Localization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Localization;
using Volo.Abp.MultiTenancy;

namespace JcStack.AttendanceHost.Permissions;

public class AttendanceHostPermissionDefinitionProvider : PermissionDefinitionProvider
{
    public override void Define(IPermissionDefinitionContext context)
    {
        var myGroup = context.AddGroup(AttendanceHostPermissions.GroupName);

        //Define your own permissions here. Example:
        //myGroup.AddPermission(AttendanceHostPermissions.MyPermission1, L("Permission:MyPermission1"));
    }

    private static LocalizableString L(string name)
    {
        return LocalizableString.Create<AttendanceHostResource>(name);
    }
}
