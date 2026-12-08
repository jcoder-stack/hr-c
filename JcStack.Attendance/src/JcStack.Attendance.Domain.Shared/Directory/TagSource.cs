namespace JcStack.Attendance.Directory;

/// <summary>标签是谁维护的。企微同步来的标签整条只读，手工改动会被拒绝——
/// 混合来源的成员表在下一次同步时无法区分「该覆盖的」与「要留下的」。</summary>
public enum TagSource
{
    Manual = 0,
    WeCom = 1
}
