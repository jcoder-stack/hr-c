using JcStack.Attendance.Localization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Localization;

namespace JcStack.Attendance.Permissions;

public class AttendancePermissionDefinitionProvider : PermissionDefinitionProvider
{
    public override void Define(IPermissionDefinitionContext context)
    {
        var group = context.AddGroup(AttendancePermissions.GroupName, L("Permission:Attendance"));

        var employees = group.AddPermission(AttendancePermissions.Employees.Default, L("Permission:Employees"));
        employees.AddChild(AttendancePermissions.Employees.Update, L("Permission:Employees.Update"));
        // 与 Update 并列而非它的子项：OA 的离职流程回写只该拿到登记离职日期，不该顺带能改姓名与部门
        employees.AddChild(AttendancePermissions.Employees.Terminate, L("Permission:Employees.Terminate"));
        employees.AddChild(AttendancePermissions.Employees.BindAccount, L("Permission:Employees.BindAccount"));

        // 部门只能改编码、删除；名称与层级来自企微花名册，没有新建入口
        var departments = group.AddPermission(AttendancePermissions.Departments.Default, L("Permission:Departments"));
        departments.AddChild(AttendancePermissions.Departments.Update, L("Permission:Departments.Update"));
        departments.AddChild(AttendancePermissions.Departments.Delete, L("Permission:Departments.Delete"));

        AddCrud(group, AttendancePermissions.Shifts.Default, "Shifts",
            AttendancePermissions.Shifts.Create, AttendancePermissions.Shifts.Update, AttendancePermissions.Shifts.Delete);
        AddCrud(group, AttendancePermissions.HolidayCalendars.Default, "HolidayCalendars",
            AttendancePermissions.HolidayCalendars.Create, AttendancePermissions.HolidayCalendars.Update, AttendancePermissions.HolidayCalendars.Delete);
        AddCrud(group, AttendancePermissions.AttendanceGroups.Default, "AttendanceGroups",
            AttendancePermissions.AttendanceGroups.Create, AttendancePermissions.AttendanceGroups.Update, AttendancePermissions.AttendanceGroups.Delete);
        AddCrud(group, AttendancePermissions.RuleMappings.Default, "RuleMappings",
            AttendancePermissions.RuleMappings.Create, AttendancePermissions.RuleMappings.Update, AttendancePermissions.RuleMappings.Delete);
        AddCrud(group, AttendancePermissions.Assignments.Default, "Assignments",
            AttendancePermissions.Assignments.Create, AttendancePermissions.Assignments.Update, AttendancePermissions.Assignments.Delete);
        AddCrud(group, AttendancePermissions.EmployeeTags.Default, "EmployeeTags",
            AttendancePermissions.EmployeeTags.Create, AttendancePermissions.EmployeeTags.Update, AttendancePermissions.EmployeeTags.Delete);

        var schedules = group.AddPermission(AttendancePermissions.Schedules.Default, L("Permission:Schedules"));
        schedules.AddChild(AttendancePermissions.Schedules.Generate, L("Permission:Schedules.Generate"));
        var settings = group.AddPermission(AttendancePermissions.Settings.Default, L("Permission:Settings"));
        settings.AddChild(AttendancePermissions.Settings.Update, L("Permission:Settings.Update"));

        var imports = group.AddPermission(AttendancePermissions.Imports.Default, L("Permission:Imports"));
        imports.AddChild(AttendancePermissions.Imports.Create, L("Permission:Imports.Create"));
        imports.AddChild(AttendancePermissions.Imports.Rollback, L("Permission:Imports.Rollback"));
        group.AddPermission(AttendancePermissions.Punches.Default, L("Permission:Punches"));
        group.AddPermission(AttendancePermissions.Requests.Default, L("Permission:Requests"));

        var calculation = group.AddPermission(AttendancePermissions.Calculation.Default, L("Permission:Calculation"));
        calculation.AddChild(AttendancePermissions.Calculation.Recalculate, L("Permission:Calculation.Recalculate"));
        AddCrud(group, AttendancePermissions.RequestPolicies.Default, "RequestPolicies",
            AttendancePermissions.RequestPolicies.Create, AttendancePermissions.RequestPolicies.Update, AttendancePermissions.RequestPolicies.Delete);

        var corrections = group.AddPermission(AttendancePermissions.Corrections.Default, L("Permission:Corrections"));
        corrections.AddChild(AttendancePermissions.Corrections.Create, L("Permission:Corrections.Create"));
        corrections.AddChild(AttendancePermissions.Corrections.Revoke, L("Permission:Corrections.Revoke"));

        var periods = group.AddPermission(AttendancePermissions.Periods.Default, L("Permission:Periods"));
        periods.AddChild(AttendancePermissions.Periods.Summarize, L("Permission:Periods.Summarize"));
        periods.AddChild(AttendancePermissions.Periods.Close, L("Permission:Periods.Close"));
        periods.AddChild(AttendancePermissions.Periods.Reopen, L("Permission:Periods.Reopen"));
        periods.AddChild(AttendancePermissions.Periods.Export, L("Permission:Periods.Export"));
        periods.AddChild(AttendancePermissions.Periods.Inspect, L("Permission:Periods.Inspect"));

        var flexible = group.AddPermission(AttendancePermissions.FlexibleHours.Default, L("Permission:FlexibleHours"));
        flexible.AddChild(AttendancePermissions.FlexibleHours.Export, L("Permission:FlexibleHours.Export"));

        var sync = group.AddPermission(AttendancePermissions.Sync.Default, L("Permission:Sync"));
        sync.AddChild(AttendancePermissions.Sync.Run, L("Permission:Sync.Run"));
        sync.AddChild(AttendancePermissions.Sync.Configure, L("Permission:Sync.Configure"));

        // 只能给自己建；ManageAll 只看与撤销，不能替别人建，谁建谁用，归属不混
        var mcpKeys = group.AddPermission(AttendancePermissions.McpKeys.Default, L("Permission:McpKeys"));
        mcpKeys.AddChild(AttendancePermissions.McpKeys.ManageAll, L("Permission:McpKeys.ManageAll"));
    }

    private void AddCrud(PermissionGroupDefinition group, string @default, string key, string create, string update, string delete)
    {
        var p = group.AddPermission(@default, L("Permission:" + key));
        p.AddChild(create, L("Permission:" + key + ".Create"));
        p.AddChild(update, L("Permission:" + key + ".Update"));
        p.AddChild(delete, L("Permission:" + key + ".Delete"));
    }

    private static LocalizableString L(string name)
    {
        return LocalizableString.Create<AttendanceResource>(name);
    }
}
