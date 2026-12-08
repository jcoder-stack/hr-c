import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { toDateInput } from "@/components/attendance/time";
import { isRestKind } from "@/routes/_layout/_authed/periods/-day-calendar";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";
import { punchDimmed, punchLegendKeys } from "@/routes/_layout/_authed/periods/$code/-punch-legend";
import { dayShiftOf, hasWorked, type ScheduleDiff, scheduleDiff, scheduleDiffOf } from "@/routes/_layout/_authed/periods/$code/-punch-shifts";
import type { ScheduleTarget } from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";

/** 个人排班弹窗里「排成休息」的取值；与班次 GUID 不会撞上。 */
export const REST = "rest";

/** 一组待排：这几天排成同一个班次（或休息）。 */
export interface PendingGroup {
  dates: string[];
  shift: string;
}

/** 多组待排合成每天最终排什么：同一天被排了两次，以后一次为准。 */
export function pendingAssignments(groups: PendingGroup[]): Map<string, string> {
  const result = new Map<string, string>();
  for (const group of groups) for (const date of group.dates) result.set(date, group.shift);
  return result;
}

/** 每天排什么 → 按班次归天的写入目标；休息不带班次。 */
export function targetsOf(employeeId: string, assignments: Map<string, string>): ScheduleTarget[] {
  const byShift = new Map<string, string[]>();
  for (const [date, shift] of [...assignments.entries()].sort(([a], [b]) => a.localeCompare(b))) {
    byShift.set(shift, [...(byShift.get(shift) ?? []), date]);
  }
  return [...byShift.entries()].map(([shift, dates]) => ({ employeeId, dates, shiftId: shift === REST ? null : shift }));
}

/**
 * 弹窗格子的红框：没记下时与个人日历的排班对比相同；记下了，只有当天后端判了班次不符或是休息日才按新班次当场重判
 * （只是预判，保存重算后以核算为准），其余天不因待排新增红框。
 * crossesOf 给班次 id 返回它跨不跨零点，不知道（弹性、自由打卡）就不判。
 * 判了不符却说不出日夜对不上的天，靠日夜标签预判不出核算会改判：没有标签的只在改排跨零点的班时去掉红框，
 * 标签与排班对得上的照旧画框。
 */
export function dialogDiff(
  day: DayDto,
  pendingShift: string | undefined,
  crossesOf: (shiftId: string) => boolean | null,
): ScheduleDiff | null {
  const actual = dayShiftOf(day);
  const current = scheduleDiff(day, actual);
  const mismatched = ((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) !== 0;
  if (pendingShift === undefined || !(mismatched || isRestKind(day.kind))) return current;
  if (pendingShift === REST) return hasWorked(actual) ? "workedOnRest" : null;
  if (current === "nightTailOnDayShift") return crossesOf(pendingShift) === true ? null : current;
  const predicted = scheduleDiffOf(actual.label, false, crossesOf(pendingShift));
  return current === "shiftMismatch" ? (predicted ?? current) : predicted;
}

/**
 * 「选中亮着的天」：按图例与排班对比的口径亮着的天。休息日只在本人当前这一类的名单里才选——
 * 「没排班有打卡」要排的正是休息日；名单外顺带亮起来的休息日，改成上班会改变休息日加班的口径，要 HR 逐格点自己决定。
 */
export function litDates(
  days: DayDto[],
  filter: ReadonlySet<string>,
  diffOf: (day: DayDto) => ScheduleDiff | null,
  listed: ReadonlySet<string>,
): string[] {
  return days
    .filter((day) => {
      if (isRestKind(day.kind) && !listed.has(toDateInput(day.date))) return false;
      const diff = diffOf(day);
      return !punchDimmed(filter, punchLegendKeys(dayShiftOf(day), diff), true, diff);
    })
    .map((day) => toDateInput(day.date))
    .filter(Boolean)
    .sort();
}

/** 这些天里排班是休息的：改成上班要提示 HR。 */
export function restDatesIn(dates: string[], days: DayDto[]): string[] {
  const rest = new Set(days.filter((day) => isRestKind(day.kind)).map((day) => toDateInput(day.date)));
  return dates.filter((date) => rest.has(date));
}

/** 排班异常里有、逐日数据里没有的日子：当天没有排班行（逐日数据只按排班行出天），但人来打了卡。弹窗把它们标出来、说明要先分考勤组。 */
export function unscheduledDates(days: DayDto[], anomalyDates: string[]): string[] {
  const known = new Set(days.map((day) => toDateInput(day.date)));
  return [...new Set(anomalyDates.map(toDateInput))].filter((date) => date && !known.has(date)).sort();
}
