import { issueFlagKeys } from "@/routes/_layout/_authed/periods/-employee-days";

export interface MonthState {
  code?: string | null;
  selected?: boolean;
  isClosed?: boolean;
  summarizedAtUtc?: string | null;
  unreviewedEmployees?: number | null;
  unreviewedDays?: number | null;
  asOf?: string | null;
}

export type PeriodState =
  | { kind: "formal" }
  | { kind: "estimate"; employees: number; days: number; asOf: string | null }
  | { kind: "missing"; codes: string[] };

/** 所选月份合起来是什么状态：有没汇总（或没有周期）的月份就缺数；全部封账是正式数；否则暂估，写明还有多少人、天没复核，
 *  月份没过完时再写数字截至哪天（只可能是最近那个月）。 */
export function periodState(months: readonly MonthState[]): PeriodState {
  const selected = months.filter((m) => m.selected);
  const missing = selected.filter((m) => !m.code || !m.summarizedAtUtc);
  if (missing.length > 0) return { kind: "missing", codes: missing.map((m) => m.code ?? "") };
  const open = selected.filter((m) => !m.isClosed);
  if (open.length === 0) return { kind: "formal" };
  return {
    kind: "estimate",
    employees: open.reduce((sum, m) => sum + (m.unreviewedEmployees ?? 0), 0),
    days: open.reduce((sum, m) => sum + (m.unreviewedDays ?? 0), 0),
    asOf: selected.find((m) => m.asOf)?.asOf?.slice(0, 10) ?? null,
  };
}

const byName = new Intl.Collator("zh-Hans-CN").compare;

/** ABP 的排序串（`field desc`，多列逗号分隔）只取第一列；本地数据一次拿全，在前端排。
 *  空值排在最后，同值按姓名拼音，免得排序后行序随机跳动。 */
export function sortRows<T extends { name?: string | null }>(rows: readonly T[], sorting: string | undefined, fallback: string): T[] {
  const [field, dir] = (sorting || fallback).split(",")[0].trim().split(/\s+/);
  const sign = dir?.toLowerCase() === "desc" ? -1 : 1;
  const value = (row: T) => (row as Record<string, unknown>)[field];
  return [...rows].sort((a, b) => {
    const x = value(a);
    const y = value(b);
    if (x == null && y == null) return byName(a.name ?? "", b.name ?? "");
    if (x == null) return 1;
    if (y == null) return -1;
    const cmp = typeof x === "number" && typeof y === "number" ? x - y : byName(String(x), String(y));
    return cmp !== 0 ? cmp * sign : byName(a.name ?? "", b.name ?? "");
  });
}

/** 迟到人次较上月：没有上月数字时为 null（显示「—」而不是 0）。 */
export function lateDelta(current: number, previous: number | null | undefined): number | null {
  return previous == null ? null : current - previous;
}

/** 「标出迟到 ≥ N 次」：空或非正整数表示不标。只在本页高亮，不保存。 */
export function parseLateLine(text: string): number | null {
  if (!/^\d+$/.test(text.trim())) return null;
  const n = Number(text.trim());
  return n > 0 ? n : null;
}

export interface DayLine {
  date: string;
  keys: string[];
  /** 原始结果有、最终结果没有：纠正、补卡、请假覆盖后已不算的异常。 */
  excused: boolean;
  corrected: boolean;
}

/** 个人 sheet 的逐天异常：最终仍算的照列；原始有、最终没有的另列一行划掉，HR 一眼看出哪些被抵掉了。 */
export function dayLines(
  days: readonly { date?: string; issueFlags?: number; rawFigures?: { issueFlags?: number } | null; correctionId?: string | null }[],
): DayLine[] {
  const lines: DayLine[] = [];
  for (const day of days) {
    const date = (day.date ?? "").slice(0, 10);
    const final = day.issueFlags ?? 0;
    const raw = day.rawFigures?.issueFlags ?? final;
    if (final) lines.push({ date, keys: issueFlagKeys(final), excused: false, corrected: false });
    const dropped = raw & ~final;
    if (dropped) lines.push({ date, keys: issueFlagKeys(dropped), excused: true, corrected: Boolean(day.correctionId) });
  }
  return lines;
}

/** 默认周期：汇总过的周期里最近一个已经结束的——管理层要看的是能和月报对上的整月数；
 *  都没结束时才退到最新的一个。`periods` 已按起始日期倒序。 */
export function pickDefaultPeriod<T extends { dateTo?: string | null }>(periods: readonly T[], today: string): T | undefined {
  return periods.find((p) => (p.dateTo ?? "").slice(0, 10) < today) ?? periods[0];
}
