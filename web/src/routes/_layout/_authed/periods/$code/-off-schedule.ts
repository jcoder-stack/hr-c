import type { JcStackAttendancePolicyShiftDto as ShiftDto } from "@/api/models";
import { dayNumber, toDateInput, toDayTimeInput } from "@/components/attendance/time";

/** 与后端 `ShiftType` 的整数值一致：只有固定班有确定的上下班时刻。 */
const SHIFT_TYPE_FIXED = 0;

/** 与后端 `OffScheduleStatus` 的整数值一致。 */
export const OFF_SCHEDULE_STATUS = { Pending: 0, Reviewed: 1 } as const;

/** 与后端 `OffScheduleReason` 的整数值一致。 */
export const OFF_SCHEDULE_REASON = { Overtime: 0, Incidental: 1, Other: 2 } as const;
export type OffScheduleReason = (typeof OFF_SCHEDULE_REASON)[keyof typeof OFF_SCHEDULE_REASON];

const MINUTES_PER_DAY = 1440;

/** "08:00:00" / "1.06:00:00"（次日）→ 距当天零点的分钟数。 */
function dayTimeMinutes(value: string | null | undefined): number {
  const { time, nextDay } = toDayTimeInput(value);
  const [hours, minutes] = time.split(":");
  return (nextDay ? MINUTES_PER_DAY : 0) + Number(hours) * 60 + Number(minutes ?? 0);
}

/** 打卡时刻（"HH:mm[:ss]" 或本地 "yyyy-MM-ddTHH:mm:ss"）→ 距 `baseDate` 零点的分钟数；不带日期的按当天算。 */
function punchMinutes(value: string, baseDate: string): number {
  const t = value.indexOf("T");
  const clock = t >= 0 ? value.slice(t + 1) : value;
  const [hours, minutes, seconds] = clock.split(":");
  const days = t >= 0 && baseDate ? dayNumber(value.slice(0, 10)) - dayNumber(baseDate) : 0;
  return days * MINUTES_PER_DAY + Number(hours) * 60 + Number(minutes ?? 0) + Number.parseFloat(seconds ?? "0") / 60;
}

/**
 * 当天的卡有没有盖住要排的班次时段——没盖住时排上这个班，多半会判迟到、早退或缺卡，弹窗只提示不拦。
 * 固定班：少于 2 张卡，或首张卡晚于首段上班 + 迟到容许，或末张卡早于末段下班 − 早退容许（下班在次日的按次日比）。
 * 弹性与自由打卡没有固定的上下班时刻，不提示。
 *
 * @param date 这些卡归属的日子；不给时取首张带日期的卡的日子。
 */
export function coverageShortfall(
  punchesLocal: string[],
  shift: Pick<ShiftDto, "type" | "segments" | "lateToleranceMinutes" | "earlyLeaveToleranceMinutes">,
  date?: string,
): boolean {
  if (shift.type !== SHIFT_TYPE_FIXED) return false;
  const segments = shift.segments ?? [];
  if (segments.length === 0) return false;
  if (punchesLocal.length < 2) return true;
  const base = date ?? toDateInput(punchesLocal.find((punch) => punch.includes("T")));
  const times = punchesLocal.map((punch) => punchMinutes(punch, base)).sort((a, b) => a - b);
  const start = Math.min(...segments.map((segment) => dayTimeMinutes(segment.start)));
  const end = Math.max(...segments.map((segment) => dayTimeMinutes(segment.end)));
  return (
    times[0] > start + (shift.lateToleranceMinutes ?? 0) ||
    times[times.length - 1] < end - (shift.earlyLeaveToleranceMinutes ?? 0)
  );
}

/** 当天没有排班行的人没有考勤组：按员工写的例外排班对他们不生效，要先分考勤组。 */
export function splitByGroup<T extends { attendanceGroupId?: string | null }>(
  rows: T[],
): { withGroup: T[]; noGroup: T[] } {
  const withGroup: T[] = [];
  const noGroup: T[] = [];
  for (const row of rows) (row.attendanceGroupId ? withGroup : noGroup).push(row);
  return { withGroup, noGroup };
}

/** 默认打开第一个还有待处理的日子；全部处理完时打开第一天。 */
export function defaultDate(dates: { date?: string; pending?: number }[]): string | null {
  const first = dates.find((day) => (day.pending ?? 0) > 0) ?? dates[0];
  return first?.date ? toDateInput(first.date) : null;
}

/** 固定班的首段上班到末段下班，弹窗里写明排的是哪个时段；弹性与自由打卡没有固定时段。 */
export function shiftSpan(
  shift: Pick<ShiftDto, "type" | "segments">,
): { start: string; end: string; endNextDay: boolean } | null {
  const segments = shift.segments ?? [];
  if (shift.type !== SHIFT_TYPE_FIXED || segments.length === 0) return null;
  const end = toDayTimeInput(segments[segments.length - 1].end);
  return { start: toDayTimeInput(segments[0].start).time, end: end.time, endNextDay: end.nextDay };
}

/** 按部门数人数，人多的部门在前。 */
export function departmentCounts<T extends { departments?: string | null }>(
  rows: T[],
): { department: string; people: number }[] {
  const counts = new Map<string, number>();
  for (const row of rows) {
    const department = row.departments ?? "";
    counts.set(department, (counts.get(department) ?? 0) + 1);
  }
  return [...counts]
    .map(([department, people]) => ({ department, people }))
    .sort((a, b) => b.people - a.people || a.department.localeCompare(b.department, "zh-Hans-CN"));
}
