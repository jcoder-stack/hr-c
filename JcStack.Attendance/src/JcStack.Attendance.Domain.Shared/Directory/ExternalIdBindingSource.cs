namespace JcStack.Attendance.Directory;

/// <summary>外部账号绑定的来源：存量数据无从考证来源，一律记为 Legacy。</summary>
public enum ExternalIdBindingSource
{
    Legacy = 0,
    AutoByName = 1,
    Manual = 2
}
