import type { JcStackAttendanceSettlementEmployeePeriodSummaryDto } from "@/api/models";

export interface LeaveBreakdownItem {
  /** 缺省表示法定假。 */
  leaveType?: number;
  days: number;
}

/**
 * 请假一行里合计之后的拆分：法定假在前，再按假别列，有天数才列。
 * 法定假不是请假、不在请假合计里，放在这一行是 HR 的看法——都是「没上班」的日子。
 */
export function leaveBreakdown(
  summary: Pick<JcStackAttendanceSettlementEmployeePeriodSummaryDto, "publicHolidayDays" | "leaveByType">,
): LeaveBreakdownItem[] {
  const holidays = summary.publicHolidayDays ?? 0;
  const byType = (summary.leaveByType ?? [])
    .filter((item) => (item.days ?? 0) > 0)
    .map((item) => ({ leaveType: item.leaveType ?? 0, days: item.days ?? 0 }))
    .sort((a, b) => a.leaveType - b.leaveType);
  return holidays > 0 ? [{ days: holidays }, ...byType] : byType;
}
