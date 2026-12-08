import type {
  JcStackAttendanceSettlementFrontlineDayDto as Day,
  JcStackAttendanceSettlementFrontlineDecisionInput as DecisionInput,
  JcStackAttendanceSettlementFrontlinePersonDto as Person,
  JcStackAttendanceSettlementFrontlineReconcileResultDto as Result,
} from "@/api/models";

/** 后端 FrontlineDayIssue 的位。 */
export const DAY_ISSUE = {
  Hours: 1,
  PersonalLeave: 2,
  OtherLeave: 4,
  Holiday: 8,
  Absent: 16,
  Overtime: 32,
  LeaveDuration: 64,
  ClerkLeaveMissing: 128,
} as const;

export const DAY_ISSUE_KEYS: [number, string][] = [
  [DAY_ISSUE.Hours, "App::Frontline:IssueHours"],
  [DAY_ISSUE.PersonalLeave, "App::Frontline:IssuePersonalLeave"],
  [DAY_ISSUE.OtherLeave, "App::Frontline:IssueOtherLeave"],
  [DAY_ISSUE.Holiday, "App::Frontline:IssueHoliday"],
  [DAY_ISSUE.Absent, "App::Frontline:IssueAbsent"],
  [DAY_ISSUE.Overtime, "App::Frontline:IssueOvertime"],
  [DAY_ISSUE.LeaveDuration, "App::Frontline:IssueLeaveDuration"],
  [DAY_ISSUE.ClerkLeaveMissing, "App::Frontline:IssueClerkLeaveMissing"],
];

/** 后端 FrontlineDecision。 */
export const DECISION = { None: 0, UseClerk: 1, KeepSystem: 2 } as const;
type Decision = (typeof DECISION)[keyof typeof DECISION];

/** 后端 ClerkChoiceUnavailable：0 表示能以文员为准，其余是不能的原因。 */
export const CLERK_UNAVAILABLE_KEYS: Record<number, string> = {
  1: "App::Frontline:ClerkUnavailableCell",
  2: "App::Frontline:ClerkUnavailableNoSchedule",
  3: "App::Frontline:ClerkUnavailableMarksOnOffDay",
  4: "App::Frontline:ClerkUnavailableNoWorkdayShift",
  5: "App::Frontline:ClerkUnavailableScheduleOverridden",
  6: "App::Frontline:ClerkUnavailableOvertimeNotCounted",
  7: "App::Frontline:ClerkUnavailableOvertimeIgnored",
};

/** 后端 FrontlineCompareItems 的位：对账比哪些项。 */
export const COMPARE_ITEM = {
  RegularHours: 1,
  Overtime: 2,
  LeaveDuration: 4,
  LeaveType: 8,
  Holiday: 16,
  Absent: 32,
  WorkDays: 64,
} as const;

export const COMPARE_ITEM_KEYS: [number, string][] = [
  [COMPARE_ITEM.RegularHours, "App::Frontline:CompareRegularHours"],
  [COMPARE_ITEM.Overtime, "App::Frontline:CompareOvertime"],
  [COMPARE_ITEM.LeaveDuration, "App::Frontline:CompareLeaveDuration"],
  [COMPARE_ITEM.LeaveType, "App::Frontline:CompareLeaveType"],
  [COMPARE_ITEM.Holiday, "App::Frontline:CompareHoliday"],
  [COMPARE_ITEM.Absent, "App::Frontline:CompareAbsent"],
  [COMPARE_ITEM.WorkDays, "App::Frontline:CompareWorkDays"],
];

const ALL_COMPARE_ITEMS = COMPARE_ITEM_KEYS.reduce((all, [bit]) => all | bit, 0);

/** 第一次打开只比工时（正班、加班）与请假时长；其余项由 HR 勾上。 */
export const DEFAULT_COMPARE_ITEMS = COMPARE_ITEM.RegularHours | COMPARE_ITEM.Overtime | COMPARE_ITEM.LeaveDuration;

const COMPARE_ITEMS_STORAGE_KEY = "attendance.frontline.compareItems";

/** 读浏览器里记下的对比项；读不到、坏了按默认。 */
export function readCompareItems(storage?: Pick<Storage, "getItem">): number {
  try {
    const raw = (storage ?? localStorage).getItem(COMPARE_ITEMS_STORAGE_KEY);
    if (raw === null || raw === undefined || !/^\d+$/.test(raw)) return DEFAULT_COMPARE_ITEMS;
    return Number(raw) & ALL_COMPARE_ITEMS;
  } catch {
    return DEFAULT_COMPARE_ITEMS;
  }
}

export function writeCompareItems(value: number, storage?: Pick<Storage, "setItem">): void {
  try {
    (storage ?? localStorage).setItem(COMPARE_ITEMS_STORAGE_KEY, String(value & ALL_COMPARE_ITEMS));
  } catch {
    // 存不下就只在本次页面里生效
  }
}

export const hasItem = (items: number | null | undefined, bit: number) => ((items ?? 0) & bit) === bit;

type Total = NonNullable<Person["totals"]>[number];

/** 「月合计对不上的」要列的项：勾上的看 agree；没勾的只在文员与系统数字确实不同时列出，并标记为已忽略。
 * 没勾请假时长时请假总时长只供请假合计列显示，不再列。 */
export function differingTotals(totals: Total[] | null | undefined): { total: Total; ignored: boolean }[] {
  const round = (n: number | null | undefined) => Math.round((n ?? 0) * 10) / 10;
  const out: { total: Total; ignored: boolean }[] = [];
  for (const total of totals ?? []) {
    if (total.ignored) {
      if (total.key === LEAVE_TOTAL_KEY) continue;
      if (round(total.theirs) !== round(total.ours)) out.push({ total, ignored: true });
    } else if (!total.agree) {
      out.push({ total, ignored: false });
    }
  }
  return out;
}

/** 后端月合计里正班总时长、请假总时长那两行的 key。 */
export const WORK_HOURS_TOTAL_KEY = "正班总时长";
export const LEAVE_TOTAL_KEY = "请假总时长";

const oneDecimal = (n: number | null | undefined) => String(Math.round((n ?? 0) * 10) / 10);

/** 逐人逐天表的「总工时」「请假合计」（文员 / 系统）：取月合计里那一行，一位小数；文员合计列不是数字时照原文显示，算不一致。
 * 没有这一行（未参与对账、表里没有假别列）返回 undefined。 */
export function totalPair(
  totals: Total[] | null | undefined,
  key: string,
): { text: string; agree: boolean } | undefined {
  const t = (totals ?? []).find((x) => x.key === key);
  if (!t) return undefined;
  const theirs = t.theirs == null ? (t.theirText ?? "") : oneDecimal(t.theirs);
  return {
    text: `${theirs} / ${oneDecimal(t.ours)}`,
    agree: theirs === oneDecimal(t.ours),
  };
}

/** 这一格不能以文员为准的原因词条；能用、或后端没给原因时为 undefined。 */
export function clerkUnavailableKey(day: Day): string | undefined {
  if (day.canUseClerk) return undefined;
  return CLERK_UNAVAILABLE_KEYS[day.clerkUnavailable ?? 0];
}

/** 一天的处理状态：待处理（含文员表改过、原选择失效的）、已以文员为准、已以系统为准、没有差异（只是选过、仍列出来供解除）。 */
export type DayState = "pending" | "useClerk" | "keepSystem" | "settled";

export function dayState(day: Day): DayState {
  const differs = (day.issues ?? 0) !== 0;
  if (day.decision === DECISION.UseClerk) return day.decisionStale ? "pending" : "useClerk";
  if (day.decision === DECISION.KeepSystem) return day.decisionStale && differs ? "pending" : "keepSystem";
  return differs ? "pending" : "settled";
}

export type DayRow = {
  id: string;
  employeeId: string;
  name: string;
  weComAccount?: string | null;
  department?: string | null;
  attendanceGroup?: string | null;
  source: string;
  day: Day;
  state: DayState;
};

export function toRow(person: Person, day: Day): DayRow {
  return {
    id: `${person.employeeId}|${person.source}|${day.date}`,
    employeeId: person.employeeId ?? "",
    name: person.name ?? "",
    weComAccount: person.weComAccount,
    department: person.department,
    attendanceGroup: person.attendanceGroup,
    source: person.source ?? "",
    day,
    state: dayState(day),
  };
}

/** 逐日差异表：只列对不上的天和选过的天（后端给的是整月）；按日期、来源、姓名排，同一天的人挨在一起，周六这类整批的差异一眼看得出。 */
export function dayRows(people: Person[]): DayRow[] {
  const rows: DayRow[] = [];
  for (const person of people) {
    for (const day of person.days ?? []) {
      if ((day.issues ?? 0) === 0 && (day.decision ?? DECISION.None) === DECISION.None) continue;
      rows.push(toRow(person, day));
    }
  }
  return rows.sort(
    (a, b) =>
      (a.day.date ?? "").localeCompare(b.day.date ?? "") ||
      a.source.localeCompare(b.source) ||
      a.name.localeCompare(b.name),
  );
}

export type GridPerson = { id: string; person: Person; cells: Map<string, DayRow>; pending: number };

/** 逐人逐天：每人一行、每天一格；来源与姓名筛选，默认只看还有待处理天的人。日期取所有人的天的并集。 */
export function personGrid(
  people: Person[],
  filter: { source?: string; name?: string; pendingOnly: boolean },
): { dates: string[]; rows: GridPerson[] } {
  const dates = new Set<string>();
  const rows: GridPerson[] = [];
  for (const person of people) {
    if (filter.source && person.source !== filter.source) continue;
    if (filter.name && !(person.name ?? "").includes(filter.name)) continue;
    const cells = new Map<string, DayRow>();
    for (const day of person.days ?? []) {
      if (!day.date) continue;
      dates.add(day.date);
      cells.set(day.date, toRow(person, day));
    }
    const pending = [...cells.values()].filter((c) => c.state === "pending").length;
    if (filter.pendingOnly && pending === 0) continue;
    rows.push({ id: `${person.employeeId}|${person.source}`, person, cells, pending });
  }
  rows.sort(
    (a, b) =>
      (a.person.source ?? "").localeCompare(b.person.source ?? "") ||
      (a.person.name ?? "").localeCompare(b.person.name ?? ""),
  );
  return { dates: [...dates].sort(), rows };
}

/** 按人一键确认要处理的天：这些人的待处理天（含原选择失效的）；仍生效的选择不动，不覆盖 HR 逐天做过的决定。 */
export function pendingDayRows(people: Person[]): DayRow[] {
  return people.flatMap((person) =>
    (person.days ?? []).map((day) => toRow(person, day)).filter((row) => row.state === "pending"),
  );
}

/** 勾选的行里真正要提交的：已经是这个选择且没失效的跳过；以文员为准只收能套用的格子（能不能套用由后端判好）。 */
export function decisionItems(
  rows: DayRow[],
  decision: Decision,
): { items: DecisionInput[]; skipped: number; unavailable: number } {
  const items: DecisionInput[] = [];
  let skipped = 0;
  let unavailable = 0;
  for (const row of rows) {
    const already = row.day.decision === decision && !row.day.decisionStale;
    const cannot = decision === DECISION.UseClerk && !row.day.canUseClerk;
    if (already || cannot) {
      skipped++;
      if (cannot && !already) unavailable++;
      continue;
    }
    items.push({
      employeeId: row.employeeId,
      date: row.day.date,
      decision,
      hours: row.day.theirHours,
      // 两种选择都带文员的加班行：以系统为准时它是「已核对过的文员加班」，后端据此判之后文员表有没有改
      overtime: row.day.theirOvertimeHours ?? 0,
      marks: row.day.theirMarks,
      text: row.day.theirText ?? "",
      source: row.source,
    });
  }
  return { items, skipped, unavailable };
}

/** 选择或解除成功后就地更新结果，不必重新上传；以文员为准的天要等后台重算完系统数字才变，重新上传对账就能看到。 */
export function withDecisions(
  result: Result,
  changed: { employeeId: string; date: string }[],
  decision: Decision,
): Result {
  const keys = new Set(changed.map((c) => `${c.employeeId}|${c.date}`));
  const people = (result.people ?? []).map((person) => {
    const days = (person.days ?? []).map((day) =>
      keys.has(`${person.employeeId}|${day.date}`) ? { ...day, decision, decisionStale: false } : day,
    );
    return { ...person, days, pendingDays: days.filter((d) => dayState(d) === "pending").length };
  });
  return { ...result, people };
}

/** 部门按包含匹配（部门路径里任一段都能搜到），考勤组按名字精确匹配；空串表示不筛。 */
export function filterPeople(people: Person[], filter: { department: string; group: string }): Person[] {
  return people.filter(
    (p) =>
      (!filter.department || (p.department ?? "").includes(filter.department)) &&
      (!filter.group || p.attendanceGroup === filter.group),
  );
}

/** 只看哪些天：起止日期（含两端，空为不限）与单独排除的日期，都是 yyyy-MM-dd。只收窄看到的天，不改比对结果。 */
export type DateFilter = {
  from?: string;
  to?: string;
  excluded: ReadonlySet<string>;
};

export const isDateFiltered = (filter: DateFilter) => !!filter.from || !!filter.to || filter.excluded.size > 0;

const dateKept = (date: string | null | undefined, filter: DateFilter) =>
  !!date && (!filter.from || date >= filter.from) && (!filter.to || date <= filter.to) && !filter.excluded.has(date);

/** 每人只留筛选范围内的天，待处理天数按留下的天重数；按人一键确认、逐日表、逐人逐天都只会碰到留下的天。 */
export function withinDates(people: Person[], filter: DateFilter): Person[] {
  if (!isDateFiltered(filter)) return people;
  return people.map((person) => {
    const days = (person.days ?? []).filter((day) => dateKept(day.date, filter));
    return {
      ...person,
      days,
      pendingDays: days.filter((d) => dayState(d) === "pending").length,
    };
  });
}

/** 筛了日期之后的一致、有差异人数：只看留下的天里还有没有待处理的，月合计是整月的数，不参与。
 * 没有逐日数据的人（人工核算，不比对）两边都不算。 */
export function countByPendingDays(people: Person[], filter: DateFilter): { agree: number; differ: number } {
  let agree = 0;
  let differ = 0;
  for (const person of people) {
    const days = person.days ?? [];
    if (days.length === 0) continue;
    if (days.some((d) => dateKept(d.date, filter) && dayState(d) === "pending")) differ++;
    else agree++;
  }
  return { agree, differ };
}

/** 地址栏里的排除日期：逗号分隔的 yyyy-MM-dd，不合格式的丢掉。 */
export function parseExcludedDates(raw: string | undefined): string[] {
  return [...new Set((raw ?? "").split(",").filter((d) => /^\d{4}-\d{2}-\d{2}$/.test(d)))].sort();
}
