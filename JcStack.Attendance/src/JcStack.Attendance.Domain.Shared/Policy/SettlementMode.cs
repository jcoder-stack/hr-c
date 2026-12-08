namespace JcStack.Attendance.Policy;

/// <summary>考勤组的核算方式。System：按打卡做日核算。PresumedPresent：工作日不看打卡、推定全勤，请假外出出差照记只统计、不扣实际出勤——用于高管这类不考勤的群体。
/// Manual：只排班、收打卡、导假勤，不算日结果，月报该人一行标「人工核算」——用于销售这类由 HR 人工算考勤的群体。</summary>
public enum SettlementMode
{
    System = 0,
    Manual = 1,
    PresumedPresent = 2
}
