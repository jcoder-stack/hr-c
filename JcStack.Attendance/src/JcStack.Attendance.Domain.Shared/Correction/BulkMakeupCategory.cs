namespace JcStack.Attendance.Correction;

/// <summary>批量补卡里一天的缺卡分类；一天只归一类，按枚举顺序取第一个符合的。</summary>
public enum BulkMakeupCategory
{
    /// <summary>企微没有这个人这天的日报，不是本人忘打卡。</summary>
    WeComNoRecord = 0,
    /// <summary>要补卡的段上下班卡都没有，且当天一张卡都没有。</summary>
    AllMissing = 1,
    /// <summary>至少缺一张上班卡。</summary>
    MissingCheckIn = 2,
    /// <summary>只缺下班卡。</summary>
    MissingCheckOut = 3
}
