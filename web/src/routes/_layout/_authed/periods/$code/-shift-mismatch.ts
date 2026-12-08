import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

export interface MismatchedPunch {
  atLocal: string;
  /** 卡自己记的上下班：0 上班、1 下班 */
  side: 0 | 1;
  /** 核算把它当成了哪一侧：0 上班卡、1 下班卡 */
  usedAs: 0 | 1;
}

/**
 * 班次与打卡不符的证据：被挑作某段上班卡、自己却记着下班的卡，以及反过来的。
 * 与后端判定同一口径；作废、被取代、没有上下班信息的卡不算。
 * 只在后端判了班次与打卡不符时给：没配上对的反向卡（下班后多打一张上班卡等）后端按时刻归入、不算对不上，
 * 那种天这里也不能说「对不上」。
 */
export function mismatchedPunches(day: DayDto): MismatchedPunch[] {
  if (((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) === 0) return [];
  const sides = new Map<string, 0 | 1>();
  for (const punch of day.punches ?? []) {
    if (!punch.atLocal || punch.voided || punch.superseded || punch.side == null) continue;
    sides.set(punch.atLocal, punch.side === 0 ? 0 : 1);
  }
  const found: MismatchedPunch[] = [];
  for (const segment of day.segments ?? []) {
    const checkIn = segment.checkInLocal ?? undefined;
    const checkOut = segment.checkOutLocal ?? undefined;
    if (checkIn && sides.get(checkIn) === 1) found.push({ atLocal: checkIn, side: 1, usedAs: 0 });
    if (checkOut && sides.get(checkOut) === 0) found.push({ atLocal: checkOut, side: 0, usedAs: 1 });
  }
  return found;
}
