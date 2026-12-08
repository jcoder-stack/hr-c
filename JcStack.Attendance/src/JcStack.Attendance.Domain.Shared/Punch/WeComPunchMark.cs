namespace JcStack.Attendance.Punch;

/// <summary>企微「打卡状态」里核算要用的标记：失效（被管理员校准、补卡等取代的原始卡）与管理员校准。</summary>
public enum WeComPunchMark { None = 0, Invalid = 1, Calibrated = 2 }
