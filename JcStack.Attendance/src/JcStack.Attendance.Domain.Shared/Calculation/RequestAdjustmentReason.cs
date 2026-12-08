namespace JcStack.Attendance.Calculation;

/// <summary>申请口径让单据时长与核算采用时长不同的原因。</summary>
public enum RequestAdjustmentReason
{
    Rounding = 0,
    Minimum = 1,
    /// <summary>起步没抬满：抬出来的分钟受当天空余的班内时间限制。</summary>
    MinimumLimited = 2,
    /// <summary>这类申请没有配置口径，无从推断折算原因。</summary>
    Unconfigured = 3,
    /// <summary>采用时长与单据不同，但按当前口径推不出原因（核算后口径被改过）。</summary>
    Unexplained = 4,
    /// <summary>与首尾相连的请假算一次请假、按整串起步，补足的分钟记在整串最早那张上。</summary>
    ContiguousMinimum = 5,
    /// <summary>按时刻申请的请假，开始或结束时刻落在班内、不在整点半点也不在班次分界上，按实际计入。</summary>
    FragmentedTime = 6,
    /// <summary>按天计量的假：用到哪个半天就按那个半天的实际班内时长计，不满半天按半天。</summary>
    HalfDay = 7,
    /// <summary>HR 在假勤对比里确认以企微统计时长为准，按企微时长计入（封顶到当天没被占的班内时间）。</summary>
    StatedChosen = 8,
    /// <summary>落在一天内的请假，单据在上班前、下班后的部分照单据计入（口径开了「班外照单据计入」）。</summary>
    OutsideShift = 9
}
