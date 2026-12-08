import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

const MISSING = ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut;

/** 这天有没有缺卡。缺卡日的工时只是「能证实的那部分」，不是这天的结论。 */
export function hasMissingPunch(day: DayDto): boolean {
  return ((day.issueFlags ?? 0) & MISSING) !== 0;
}

/**
 * 缺的是哪一段、缺的是上班卡还是下班卡。
 *
 * 日历格原来显示首末卡拼成的区间（如 `07:50–17:30`），四段班中间缺一张卡时那个区间照样完整，
 * 看着像正常上了一整天。段号按显示顺序从 1 数起，不依赖后端存的 index 基数。
 */
export function missingPunchSegments(
  day: DayDto,
): { position: number; missingCheckIn: boolean; missingCheckOut: boolean }[] {
  return [...(day.segments ?? [])]
    .sort((a, b) => (a.index ?? 0) - (b.index ?? 0))
    .map((segment, order) => ({
      position: order + 1,
      missingCheckIn: ((segment.flags ?? 0) & ISSUE_FLAG.MissingCheckIn) !== 0,
      missingCheckOut: ((segment.flags ?? 0) & ISSUE_FLAG.MissingCheckOut) !== 0,
    }))
    .filter((segment) => segment.missingCheckIn || segment.missingCheckOut);
}
