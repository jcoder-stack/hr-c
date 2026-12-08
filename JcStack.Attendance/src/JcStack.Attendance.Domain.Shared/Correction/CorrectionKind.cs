namespace JcStack.Attendance.Correction;

/// <summary>人工纠正的九种形式：前三种落成原始记录，ExcuseDay 直接判定当天结果，Confirm 只标记已复核、不改任何数字，
/// ConfirmSchedule 表示 HR 确认当天排班是对的，核算不再判班次与打卡不符；LeaveDuration 是 HR 在假勤对比里选定一张请假以企微还是系统时长为准。
/// ClerkDay 与 KeepSystem 来自一线人员对账：前者按文员表那一格定当天结果，后者只记「以系统为准」、不改数字。</summary>
public enum CorrectionKind { AddPunch = 0, VoidPunch = 1, AddRequest = 2, ExcuseDay = 3, Confirm = 4, ConfirmSchedule = 5, LeaveDuration = 6, ClerkDay = 7, KeepSystem = 8 }
