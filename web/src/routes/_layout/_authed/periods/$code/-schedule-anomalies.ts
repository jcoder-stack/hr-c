import type { JcStackAttendanceScheduleScheduleAnomalyPersonDto as Person } from "@/api/models";
import { postApiAttendanceScheduleOverridesBatchBodyTargetIdsMax } from "@/api/schemas/schedule-override/schedule-override";
import { addDays, toDateInput } from "@/components/attendance/time";

/** 一批例外排班最多给多少人，与后端 `BatchScheduleOverrideDto.TargetIds` 的上限同源；人多时拆成几批。 */
export const MAX_BATCH_EMPLOYEES = postApiAttendanceScheduleOverridesBatchBodyTargetIdsMax;

/** 两类排班异常，与后端 `ScheduleAnomalyKind` 的整数值一致。 */
export const ANOMALY_KIND = { OffSchedule: 0, ShiftMismatch: 1 } as const;
export type AnomalyKind = (typeof ANOMALY_KIND)[keyof typeof ANOMALY_KIND];

/** 「随考勤组」：排上班但不指定班次，由后端按每一天所在的考勤组与版本取上班班次。Radix Select 不收空串，用一个不会撞上 GUID 的占位值。 */
export const FOLLOW_GROUP = "follow-group";

/** 连续的日子合成一段：轮班多半是一段一段换的，按段写例外排班才不会把中间不该改的日子一起改掉。 */
export function dateRanges(dates: string[]): { from: string; to: string }[] {
  const sorted = [...new Set(dates.map(toDateInput))].filter(Boolean).sort();
  const ranges: { from: string; to: string }[] = [];
  for (const date of sorted) {
    const last = ranges[ranges.length - 1];
    if (last && addDays(last.to, 1) === date) last.to = date;
    else ranges.push({ from: date, to: date });
  }
  return ranges;
}

const monthDay = (date: string) => `${Number(date.slice(5, 7))}/${Number(date.slice(8, 10))}`;

/** 「7/1–7/18、7/20」 */
export function rangeText(dates: string[]): string {
  return dateRanges(dates)
    .map((r) => (r.from === r.to ? monthDay(r.from) : `${monthDay(r.from)}–${monthDay(r.to)}`))
    .join("、");
}

/** 标题上列的日子：连续的合成一段，段数多了只列前 {@link maxSegments} 段，`truncated` 时调用方写成「…等 N 天」。 */
export function rangeSummary(dates: string[], maxSegments = 3): { text: string; truncated: boolean } {
  const ranges = dateRanges(dates);
  const shown = ranges.slice(0, maxSegments);
  return {
    text: shown.map((r) => (r.from === r.to ? monthDay(r.from) : `${monthDay(r.from)}–${monthDay(r.to)}`)).join("、"),
    truncated: ranges.length > shown.length,
  };
}

/** 给一个人哪几天排什么；`shiftId` 为 null 表示排休息。 */
export interface ScheduleTarget {
  employeeId: string;
  dates: string[];
  /** 班次 id、{@link FOLLOW_GROUP}，或 null 表示休息。 */
  shiftId: string | null;
}

/** 一次 `schedule-overrides/batch` 请求：同一段日子、同一个班次（或休息）、至多 {@link MAX_BATCH_EMPLOYEES} 人。 */
export interface OverrideRequest {
  key: string;
  from: string;
  to: string;
  shiftId: string | null;
  employeeIds: string[];
}

/** 按（班次、连续段）把人归批：后端一次请求只认一段区间、一个班次。 */
export function overrideRequests(targets: ScheduleTarget[]): OverrideRequest[] {
  const groups = new Map<string, OverrideRequest>();
  for (const target of targets) {
    for (const range of dateRanges(target.dates)) {
      const key = `${target.shiftId ?? "rest"}|${range.from}|${range.to}`;
      const entry = groups.get(key) ?? { key, ...range, shiftId: target.shiftId, employeeIds: [] };
      entry.employeeIds.push(target.employeeId);
      groups.set(key, entry);
    }
  }
  return [...groups.values()].flatMap((entry) => {
    const chunks: OverrideRequest[] = [];
    for (let i = 0; i < entry.employeeIds.length; i += MAX_BATCH_EMPLOYEES) {
      chunks.push({ ...entry, key: `${entry.key}|${i}`, employeeIds: entry.employeeIds.slice(i, i + MAX_BATCH_EMPLOYEES) });
    }
    return chunks;
  });
}

/**
 * 勾选的人各排哪几天、什么班次：统一选了班次就全体用它，否则随考勤组（只有没排班有打卡这一类有）。
 * 随考勤组不在前端替各人推班次：月中换组或考勤组换了版本时，前面的日子要按当时的组排，只有后端逐天知道。
 * 没有考勤组的人排了也不生效，调用方先用 `splitByGroup` 分出去，不传进来。
 */
export function scheduleTargets(people: Person[], explicitShiftId: string | null): ScheduleTarget[] {
  const shiftId = explicitShiftId ?? FOLLOW_GROUP;
  return people.flatMap((person) => {
    const dates = (person.days ?? []).map((day) => toDateInput(day.date)).filter(Boolean);
    return person.employeeId && dates.length > 0 ? [{ employeeId: person.employeeId, dates, shiftId }] : [];
  });
}
