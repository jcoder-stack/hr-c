import type { JcStackAttendancePolicyHolidayEntryDto } from "@/api/models";
import { addDays, dayNumber } from "@/components/attendance/time";

export const HOLIDAY_ENTRY_TYPE_KEYS: Record<number, string> = {
  0: "App::HolidayEntryType:Public",
  1: "App::HolidayEntryType:Company",
  2: "App::HolidayEntryType:WorkdayCompensation",
  3: "App::HolidayEntryType:RestCompensation",
};

/** 以日期为键：`ReplaceEntries` 按日期去重、后写覆盖先写，日历编辑同样一天只留一条。
 *  `source` 记这一条哪儿来的：预填补的可以被后续取数刷新，人工调过的不碰。 */
export type EntryMap = Map<string, { type: number; description: string; source: number }>;

/** 业务上明确「这天不是节假日」的日期。与「还没填」不同——后者两个集合里都没有，
 *  而这个区分正是预填不再把 2026-06-20 补回去的依据。 */
export type ExclusionSet = Set<string>;

export const ENTRY_SOURCE = { Manual: 0, Statutory: 1 } as const;

export function toEntryMap(
  entries: JcStackAttendancePolicyHolidayEntryDto[] | null | undefined,
): EntryMap {
  const map: EntryMap = new Map();
  for (const entry of entries ?? []) {
    if (!entry.date) continue;
    map.set(entry.date.slice(0, 10), {
      type: entry.type ?? 0,
      description: entry.description ?? "",
      source: entry.source ?? ENTRY_SOURCE.Manual,
    });
  }
  return map;
}

/** 后端不保证返回顺序，列表与提交都按日期升序，HR 读起来才是一条时间线。 */
export function toEntryList(
  map: EntryMap,
): { date: string; type: number; description: string; source: number }[] {
  return [...map.entries()]
    .sort((a, b) => a[0].localeCompare(b[0]))
    .map(([date, entry]) => ({
      date,
      type: entry.type,
      description: entry.description,
      source: entry.source,
    }));
}

export function toExclusionSet(dates: string[] | null | undefined): ExclusionSet {
  return new Set((dates ?? []).map((d) => d.slice(0, 10)));
}

/** `type` 为 null 表示清除这一段；起止写反自动交换，拖选时不必在意先点哪头。
 *
 *  清除一个**本来就有条目**的日期，会同时记一条排除——那是人在说「这天不是节假日」，
 *  而不是「还没填」。清除一个本来就没有条目的日期是无意义操作，不产生记录。
 *  反过来，给某天设上条目就要撤掉它的排除：同一天不能既是节假日又被排除。 */
export function applyRange(
  map: EntryMap,
  exclusions: ExclusionSet,
  from: string,
  to: string,
  type: number | null,
  description: string,
): { map: EntryMap; exclusions: ExclusionSet } {
  const [start, end] = dayNumber(from) <= dayNumber(to) ? [from, to] : [to, from];
  const next: EntryMap = new Map(map);
  const nextExclusions: ExclusionSet = new Set(exclusions);
  const days = dayNumber(end) - dayNumber(start);
  for (let i = 0; i <= days; i++) {
    const date = addDays(start, i);
    if (type === null) {
      if (next.delete(date)) nextExclusions.add(date);
    } else {
      next.set(date, { type, description, source: ENTRY_SOURCE.Manual });
      nextExclusions.delete(date);
    }
  }
  return { map: next, exclusions: nextExclusions };
}

/** 算出预填会补哪些日期，**不直接改数据**——补哪些由 HR 在确认弹窗里定，取消掉的会记成排除。
 *
 *  跳过三种日期：已有人工条目（人按公司口径调过的）、已被排除（业务上定过不是节假日）、
 *  以及内容与取数一致的预填条目。`overwriteManual` 打开时前两种也纳入，用于「以公告为准」重来一遍。 */
export function planPrefill(
  map: EntryMap,
  exclusions: ExclusionSet,
  year: number,
  statutory: JcStackAttendancePolicyHolidayEntryDto[] | null | undefined,
  overwriteManual = false,
): { date: string; type: number; description: string }[] {
  const plan: { date: string; type: number; description: string }[] = [];
  for (const item of statutory ?? []) {
    const date = item.date?.slice(0, 10);
    if (!date || !date.startsWith(String(year))) continue;
    const type = item.type ?? 0;
    const description = item.description ?? "";
    const current = map.get(date);
    if (current) {
      // 预填补过的条目跟着取数走；内容没变就不必列出来让人确认
      const refreshable = current.source === ENTRY_SOURCE.Statutory || overwriteManual;
      if (!refreshable) continue;
      if (current.type === type && current.description === description) continue;
    } else if (exclusions.has(date) && !overwriteManual) {
      continue;
    }
    plan.push({ date, type, description });
  }
  return plan.sort((a, b) => a.date.localeCompare(b.date));
}

/** 应用 HR 在弹窗里确认的结果：选中的写成预填来源的条目，**取消的记成排除**——
 *  取消这个动作就是在说「这天业务上不是节假日」，记下来下次才不会再问。 */
export function applyPrefill(
  map: EntryMap,
  exclusions: ExclusionSet,
  plan: { date: string; type: number; description: string }[],
  accepted: ReadonlySet<string>,
): { map: EntryMap; exclusions: ExclusionSet } {
  const next: EntryMap = new Map(map);
  const nextExclusions: ExclusionSet = new Set(exclusions);
  for (const item of plan) {
    if (accepted.has(item.date)) {
      next.set(item.date, {
        type: item.type,
        description: item.description,
        source: ENTRY_SOURCE.Statutory,
      });
      nextExclusions.delete(item.date);
    } else {
      next.delete(item.date);
      nextExclusions.add(item.date);
    }
  }
  return { map: next, exclusions: nextExclusions };
}

/** 编辑器默认打开的月份（0 起算）：今年的日历打开今天所在月，别的年份从一月开始。 */
export function initialMonth(year: number, today: string): number {
  return year === Number(today.slice(0, 4)) ? Number(today.slice(5, 7)) - 1 : 0;
}

/** 「该年国家安排已发布但没自动填入」的提示词条：空日历提示去预填，已有改动的提示去核对。 */
export function statutoryNotAdoptedKey(entryCount: number): string {
  return entryCount === 0
    ? "App::HolidayCalendar:StatutoryNotAdoptedEmpty"
    : "App::HolidayCalendar:StatutoryNotAdoptedChanged";
}
