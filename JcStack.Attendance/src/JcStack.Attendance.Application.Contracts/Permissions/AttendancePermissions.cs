namespace JcStack.Attendance.Permissions;

public static class AttendancePermissions
{
    public const string GroupName = "Attendance";

    public static class Employees { public const string Default = GroupName + ".Employees"; public const string Update = Default + ".Update"; public const string Terminate = Default + ".Terminate"; public const string BindAccount = Default + ".BindAccount"; }
    public static class Departments { public const string Default = GroupName + ".Departments"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class Shifts { public const string Default = GroupName + ".Shifts"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class HolidayCalendars { public const string Default = GroupName + ".HolidayCalendars"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class AttendanceGroups { public const string Default = GroupName + ".AttendanceGroups"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class RuleMappings { public const string Default = GroupName + ".RuleMappings"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class Assignments { public const string Default = GroupName + ".Assignments"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class EmployeeTags { public const string Default = GroupName + ".EmployeeTags"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class Schedules { public const string Default = GroupName + ".Schedules"; public const string Generate = Default + ".Generate"; }
    public static class Settings { public const string Default = GroupName + ".Settings"; public const string Update = Default + ".Update"; }
    public static class Imports { public const string Default = GroupName + ".Imports"; public const string Create = Default + ".Create"; public const string Rollback = Default + ".Rollback"; }
    public static class Punches { public const string Default = GroupName + ".Punches"; }
    public static class Requests { public const string Default = GroupName + ".Requests"; }
    public static class Calculation { public const string Default = GroupName + ".Calculation"; public const string Recalculate = Default + ".Recalculate"; }
    public static class RequestPolicies { public const string Default = GroupName + ".RequestPolicies"; public const string Create = Default + ".Create"; public const string Update = Default + ".Update"; public const string Delete = Default + ".Delete"; }
    public static class Corrections { public const string Default = GroupName + ".Corrections"; public const string Create = Default + ".Create"; public const string Revoke = Default + ".Revoke"; }
    public static class Periods { public const string Default = GroupName + ".Periods"; public const string Summarize = Default + ".Summarize"; public const string Close = Default + ".Close"; public const string Reopen = Default + ".Reopen"; public const string Export = Default + ".Export"; public const string Inspect = Default + ".Inspect"; }
    public static class FlexibleHours { public const string Default = GroupName + ".FlexibleHours"; public const string Export = Default + ".Export"; }
    public static class Sync { public const string Default = GroupName + ".Sync"; public const string Run = Default + ".Run"; public const string Configure = Default + ".Configure"; }
    public static class McpKeys { public const string Default = GroupName + ".McpKeys"; public const string ManageAll = Default + ".ManageAll"; }
}
