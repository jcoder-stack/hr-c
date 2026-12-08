using Volo.Abp.Identity;

namespace JcStack.AttendanceHost;

public static class AttendanceHostConsts
{
    public const string DbTablePrefix = "App";
    public const string? DbSchema = null;
    public const string AdminEmailDefaultValue = IdentityDataSeedContributor.AdminEmailDefaultValue;
    public const string AdminPasswordDefaultValue = "1q2w3E*";
    public const string BpRoleName = "BP";
}
