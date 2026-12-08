import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { CORRECTION_KIND, CORRECTION_STATUS } from "@/components/attendance/corrections";

/** 这天生效中的「以文员为准」纠正；没有则为 undefined。 */
export function clerkDayCorrection(day: DayDto) {
  return (day.corrections ?? []).find(
    (c) => c.kind === CORRECTION_KIND.ClerkDay && c.status === CORRECTION_STATUS.Active,
  );
}

/** 以文员为准时这天采用的数字：只列非零项，词条由调用方翻译。 */
export function clerkDayFigures(day: DayDto): { key: string; minutes: number }[] {
  const all: [string, number | undefined][] = [
    ["App::DayWorkMinutes", day.totalWorkMinutes],
    ["App::DayOvertimeMinutes", day.overtimeMinutes],
    ["App::DayLeaveMinutes", day.leaveMinutes],
    ["App::DayAbsentMinutes", day.absentMinutes],
  ];
  return all.filter(([, m]) => (m ?? 0) > 0).map(([key, minutes]) => ({ key, minutes: minutes ?? 0 }));
}
