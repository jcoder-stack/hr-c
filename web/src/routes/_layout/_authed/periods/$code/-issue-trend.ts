import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

/** 五类异常，`type` 照后端 IssueAnalysisType。缺卡把缺上班卡、缺下班卡并成一类：一人一天两头都缺也只算一人。 */
export const TREND_TYPES = [
  { key: "absent", type: 0, bits: ISSUE_FLAG.Absent, label: "App::IssueFlag:Absent" },
  { key: "missing", type: 1, bits: ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut, label: "App::IssueTrendMissing" },
  { key: "late", type: 2, bits: ISSUE_FLAG.Late, label: "App::IssueFlag:Late" },
  { key: "early", type: 3, bits: ISSUE_FLAG.EarlyLeave, label: "App::IssueFlag:EarlyLeave" },
  { key: "shift", type: 4, bits: ISSUE_FLAG.ShiftMismatch, label: "App::IssueFlag:ShiftMismatch" },
] as const;

export type TrendType = (typeof TREND_TYPES)[number];
export type TrendTypeKey = TrendType["key"];

/** 照后端 IssueFactKind。 */
export const FACT_KIND = {
  MissingPunches: 0,
  StatutoryRestNotInCalendar: 1,
  MakeupWorkday: 2,
  CalendarHoliday: 3,
  GroupRulesEffective: 4,
  ShiftRulesEffective: 5,
  PunchCount: 6,
  EmployeeOverride: 7,
  GroupOverride: 8,
  MatchedByDefault: 9,
  NoRequest: 10,
  HasRequest: 11,
  PendingRequest: 12,
  WeComNoRecord: 13,
} as const;

/** 有异常的一人一天。 */
export interface TrendRow {
  employeeId: string;
  date: string;
  groupId: string | null;
  shiftId: string | null;
  flags: number;
  lateMinutes: number;
  earlyMinutes: number;
  absentMinutes: number;
}

/** 日期 × 组 × 班次的键，应出勤人数按它取。 */
export function cellKey(date: string, groupId: string | null, shiftId: string | null): string {
  return `${date}|${groupId ?? ""}|${shiftId ?? ""}`;
}

/** 所选类型合成一个位掩码。 */
export function selectedMask(selected: readonly TrendTypeKey[]): number {
  return TREND_TYPES.filter((t) => selected.includes(t.key)).reduce((mask, t) => mask | t.bits, 0);
}

/** 至少留一类；顺序恒照 TREND_TYPES，免得点来点去图例与堆叠次序变了。 */
export function toggleType(selected: readonly TrendTypeKey[], key: TrendTypeKey): TrendTypeKey[] {
  const next = TREND_TYPES.map((t) => t.key).filter((k) => (k === key ? !selected.includes(k) : selected.includes(k)));
  return next.length > 0 ? next : [...selected];
}

export function matching(rows: readonly TrendRow[], bits: number): TrendRow[] {
  return rows.filter((r) => (r.flags & bits) !== 0);
}

/** 去重人数：同一人多天、多类都只算一次。 */
export function peopleCount(rows: readonly TrendRow[], bits: number): number {
  return new Set(matching(rows, bits).map((r) => r.employeeId)).size;
}

/** 某类的时长；班次不符挂起不计判罚，没有时长。 */
export function minutesOf(row: TrendRow, key: TrendTypeKey): number {
  if (key === "late") return row.lateMinutes;
  if (key === "early") return row.earlyMinutes;
  if (key === "absent") return row.absentMinutes;
  return 0;
}

export interface ClusterRow {
  key: string;
  date: string;
  groupId: string | null;
  shiftId: string | null;
  type: TrendType;
  employeeIds: string[];
  scheduled: number;
  /** 分母取不到时为 null，不写成 0%。 */
  share: number | null;
}

export type ClusterSort = "people" | "share";

/** 同一天、同组、同班次、同一类，2 人及以上。只排序，不设「多少算集中」的门槛。 */
export function clusters(
  rows: readonly TrendRow[],
  scheduled: ReadonlyMap<string, number>,
  selected: readonly TrendTypeKey[],
  sort: ClusterSort,
): ClusterRow[] {
  const out: ClusterRow[] = [];
  for (const type of TREND_TYPES) {
    if (!selected.includes(type.key)) continue;
    const cells = new Map<string, TrendRow[]>();
    for (const r of matching(rows, type.bits)) {
      const key = cellKey(r.date, r.groupId, r.shiftId);
      const list = cells.get(key);
      if (list) list.push(r);
      else cells.set(key, [r]);
    }
    for (const [key, list] of cells) {
      if (list.length < 2) continue;
      const total = scheduled.get(key) ?? 0;
      out.push({
        key: `${key}|${type.key}`,
        date: list[0].date,
        groupId: list[0].groupId,
        shiftId: list[0].shiftId,
        type,
        employeeIds: list.map((r) => r.employeeId),
        scheduled: total,
        share: total > 0 ? list.length / total : null,
      });
    }
  }
  const value = (c: ClusterRow) => (sort === "people" ? c.employeeIds.length : (c.share ?? 0));
  return out.sort(
    (a, b) => value(b) - value(a) || b.employeeIds.length - a.employeeIds.length || a.key.localeCompare(b.key),
  );
}

/** 这些人全月各有几天异常：天数 → 人数，天数少的在前。 */
export function dayDistribution(rows: readonly TrendRow[], employeeIds: readonly string[], bits: number): [days: number, people: number][] {
  const ids = new Set(employeeIds);
  const perPerson = new Map<string, number>();
  for (const r of matching(rows, bits)) if (ids.has(r.employeeId)) perPerson.set(r.employeeId, (perPerson.get(r.employeeId) ?? 0) + 1);
  const counts = new Map<number, number>();
  for (const days of perPerson.values()) counts.set(days, (counts.get(days) ?? 0) + 1);
  return [...counts.entries()].sort((a, b) => a[0] - b[0]);
}

export interface RepeatRow {
  employeeId: string;
  rows: TrendRow[];
  total: number;
  max: number;
}

/** 同一类有 2 天及以上的人，按天数排。可能没登记的人不进这里，他们的旷工天数会把真正反复的人挤下去。 */
export function repeats(rows: readonly TrendRow[], type: TrendType, excluded: ReadonlySet<string>): RepeatRow[] {
  const perPerson = new Map<string, TrendRow[]>();
  for (const r of matching(rows, type.bits)) {
    if (excluded.has(r.employeeId)) continue;
    const list = perPerson.get(r.employeeId);
    if (list) list.push(r);
    else perPerson.set(r.employeeId, [r]);
  }
  return [...perPerson.entries()]
    .filter(([, list]) => list.length >= 2)
    .map(([employeeId, list]) => {
      const minutes = list.map((r) => minutesOf(r, type.key));
      return { employeeId, rows: list, total: minutes.reduce((a, b) => a + b, 0), max: Math.max(...minutes) };
    })
    .sort((a, b) => b.rows.length - a.rows.length || b.total - a.total || a.employeeId.localeCompare(b.employeeId));
}

const LATE_BIN = 5;
const LATE_BINS = 6;

/** 迟到分档：5 分钟一档，超过 30 分钟并一档（`to` 为 null）。只为展示，不参与判罚。 */
export function lateBins(rows: readonly TrendRow[]): { from: number; to: number | null; count: number }[] {
  const minutes = matching(rows, ISSUE_FLAG.Late).map((r) => r.lateMinutes);
  const bins = Array.from({ length: LATE_BINS }, (_, i) => {
    const low = i * LATE_BIN;
    const high = low + LATE_BIN;
    return { from: low + 1, to: high as number | null, count: minutes.filter((m) => m > low && m <= high).length };
  });
  const top = LATE_BIN * LATE_BINS;
  return [...bins, { from: top, to: null, count: minutes.filter((m) => m > top).length }];
}

export function datesOf(from: string, to: string): string[] {
  const out: string[] = [];
  for (let t = Date.parse(`${from}T00:00:00Z`); t <= Date.parse(`${to}T00:00:00Z`); t += 86_400_000)
    out.push(new Date(t).toISOString().slice(0, 10));
  return out;
}

export function weekday(date: string): number {
  return new Date(`${date}T00:00:00Z`).getUTCDay();
}

/** 按周一到周日分组，周期头尾的半周各成一组。 */
export function weeksOf(dates: readonly string[]): string[][] {
  const weeks: string[][] = [];
  for (const date of dates) {
    const current = weeks.at(-1);
    if (current && weekday(date) !== 1) current.push(date);
    else weeks.push([date]);
  }
  return weeks;
}

/** 后端日期可能带时间部分，统一成 yyyy-MM-dd。 */
export function isoDate(value: string | null | undefined): string {
  return (value ?? "").slice(0, 10);
}

/** 旷工里有几人企微日报没有这一天，比其余几条更能说明这一集中，放最前。 */
export function orderFacts<T extends { kind?: number }>(facts: readonly T[]): T[] {
  const isNoRecord = (f: T) => f.kind === FACT_KIND.WeComNoRecord;
  return [...facts.filter(isNoRecord), ...facts.filter((f) => !isNoRecord(f))];
}

/** 有人企微日报缺失才显示「企微日报」列。 */
export function showReportColumn(silent: { weComReportMissing?: boolean }[]): boolean {
  return silent.some((s) => s.weComReportMissing === true);
}

/** 日报从哪天起没有：与周期同年只写月日，不同年（含周期自己跨年）连年份写出。 */
export function reportDate(date: string, from: string, to: string): string {
  const year = date.slice(0, 4);
  return year === from.slice(0, 4) && year === to.slice(0, 4) ? date.slice(5) : date;
}
