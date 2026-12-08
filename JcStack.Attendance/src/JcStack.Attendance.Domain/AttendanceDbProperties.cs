namespace JcStack.Attendance;

public static class AttendanceDbProperties
{
    public static string DbTablePrefix { get; set; } = "Att";

    public static string? DbSchema { get; set; } = null;

    public const string ConnectionStringName = "Attendance";
}
