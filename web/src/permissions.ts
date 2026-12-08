/** 四段式权限的惯例命名：ABP 用 `<组>.<子权限>`，写全一次就够，各处引用不再拼字符串。 */
function crud<T extends string>(base: T) {
  return {
    Default: base,
    Create: `${base}.Create`,
    Update: `${base}.Update`,
    Delete: `${base}.Delete`,
  } as const;
}

/** ABP 内置模块权限名常量，与后端 *Permissions 定义类逐一对应；业务模块权限照此格式在本文件追加。 */
export const IdentityPermissions = {
  Users: {
    Default: "AbpIdentity.Users",
    Create: "AbpIdentity.Users.Create",
    Update: "AbpIdentity.Users.Update",
    Delete: "AbpIdentity.Users.Delete",
    ManagePermissions: "AbpIdentity.Users.ManagePermissions",
  },
  Roles: {
    Default: "AbpIdentity.Roles",
    Create: "AbpIdentity.Roles.Create",
    Update: "AbpIdentity.Roles.Update",
    Delete: "AbpIdentity.Roles.Delete",
    ManagePermissions: "AbpIdentity.Roles.ManagePermissions",
  },
} as const;

export const TenantManagementPermissions = {
  Tenants: {
    Default: "AbpTenantManagement.Tenants",
    Create: "AbpTenantManagement.Tenants.Create",
    Update: "AbpTenantManagement.Tenants.Update",
    Delete: "AbpTenantManagement.Tenants.Delete",
    ManageFeatures: "AbpTenantManagement.Tenants.ManageFeatures",
    ManageConnectionStrings: "AbpTenantManagement.Tenants.ManageConnectionStrings",
  },
} as const;

export const SettingManagementPermissions = {
  Emailing: "SettingManagement.Emailing",
  EmailingTest: "SettingManagement.Emailing.Test",
  TimeZone: "SettingManagement.TimeZone",
} as const;

/** 考勤模块权限，与后端 AttendancePermissions 逐一对应。结算相关的分组留给 FE-P3。 */
export const AttendancePermissions = {
  Shifts: crud("Attendance.Shifts"),
  AttendanceGroups: crud("Attendance.AttendanceGroups"),
  RuleMappings: crud("Attendance.RuleMappings"),
  HolidayCalendars: crud("Attendance.HolidayCalendars"),
  Assignments: crud("Attendance.Assignments"),
  RequestPolicies: crud("Attendance.RequestPolicies"),
  Departments: {
    Default: "Attendance.Departments",
    Update: "Attendance.Departments.Update",
    Delete: "Attendance.Departments.Delete",
  },
  EmployeeTags: crud("Attendance.EmployeeTags"),
  Employees: {
    Default: "Attendance.Employees",
    Update: "Attendance.Employees.Update",
    Terminate: "Attendance.Employees.Terminate",
    BindAccount: "Attendance.Employees.BindAccount",
  },
  Schedules: {
    Default: "Attendance.Schedules",
    Generate: "Attendance.Schedules.Generate",
  },
  Imports: {
    Default: "Attendance.Imports",
    Create: "Attendance.Imports.Create",
    Rollback: "Attendance.Imports.Rollback",
  },
  Settings: { Default: "Attendance.Settings", Update: "Attendance.Settings.Update" },
  Sync: {
    Default: "Attendance.Sync",
    Run: "Attendance.Sync.Run",
    Configure: "Attendance.Sync.Configure",
  },
  Punches: { Default: "Attendance.Punches" },
  Requests: { Default: "Attendance.Requests" },
  Calculation: {
    Default: "Attendance.Calculation",
    Recalculate: "Attendance.Calculation.Recalculate",
  },
  Corrections: {
    Default: "Attendance.Corrections",
    Create: "Attendance.Corrections.Create",
    Revoke: "Attendance.Corrections.Revoke",
  },
  McpKeys: { Default: "Attendance.McpKeys", ManageAll: "Attendance.McpKeys.ManageAll" },
  FlexibleHours: { Default: "Attendance.FlexibleHours", Export: "Attendance.FlexibleHours.Export" },
  Periods: {
    Default: "Attendance.Periods",
    Summarize: "Attendance.Periods.Summarize",
    Close: "Attendance.Periods.Close",
    Reopen: "Attendance.Periods.Reopen",
    Export: "Attendance.Periods.Export",
    Inspect: "Attendance.Periods.Inspect",
  },
} as const;

export const FeatureManagementPermissions = {
  ManageHostFeatures: "FeatureManagement.ManageHostFeatures",
} as const;
