import type {
  JcStackAttendanceSettlementFrontlineDayDto as Day,
  JcStackAttendanceSettlementFrontlinePersonDto as Person,
  JcStackAttendanceSettlementFrontlineWorkbenchPersonDto as WorkbenchPerson,
  JcStackAttendanceSettlementOvertimeReviewDto as OvertimeRow,
} from "@/api/models";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";
import { DAY_ISSUE, DAY_ISSUE_KEYS, type DayRow, dayRows, dayState } from "@/routes/_layout/_authed/reconcile/-frontline";

/** 一线三类计薪方式：普工计时、计时、计件（同后端 PayTypes.IsFrontline）。 */
export const FRONTLINE_PAY_TYPES: readonly number[] = [1, 2, 3];

/** 工作台的标签，记在地址栏的 `tab`。 */
export const WORKBENCH_TABS = ["summary", "regular", "overtime", "leave", "clerk"] as const;
export type WorkbenchTab = (typeof WORKBENCH_TABS)[number];

/** 正班标签管的差异：工时、旷工、节假日（与后端 FrontlineComparer.RegularIssues 同口径）。 */
export const REGULAR_ISSUES = DAY_ISSUE.Hours | DAY_ISSUE.Absent | DAY_ISSUE.Holiday;
/** 假勤标签管的差异：请假时长、假别、文员没记假（与后端 FrontlineComparer.LeaveIssues 同口径）。 */
export const LEAVE_ISSUES = DAY_ISSUE.LeaveDuration | DAY_ISSUE.PersonalLeave | DAY_ISSUE.OtherLeave | DAY_ISSUE.ClerkLeaveMissing;

export const REGULAR_ISSUE_KEYS = DAY_ISSUE_KEYS.filter(([bit]) => (bit & REGULAR_ISSUES) !== 0);
export const LEAVE_ISSUE_KEYS = DAY_ISSUE_KEYS.filter(([bit]) => (bit & LEAVE_ISSUES) !== 0);

/** 文员记了假、系统这天一条请假都没有：要员工补假单，进催补假单名单（同后端 FrontlineLeaveChase.Missing）。 */
export function leaveSlipMissing(day: Day): boolean {
  if (((day.issues ?? 0) & LEAVE_ISSUES) === 0) return false;
  return (day.ourLeaves ?? []).reduce((sum, l) => sum + (l.minutes ?? 0), 0) === 0;
}

/** 正班差异按系统一侧的原因分：一天只归一类，同一类的天多半一起处理（缺卡的等补卡，迟到的照系统）。 */
export const REGULAR_CAUSES = ["missing", "late", "absent", "offday", "other"] as const;
export type RegularCause = (typeof REGULAR_CAUSES)[number];

/**
 * 系统这天为什么是这个数：不上班（休息、节假日、没排班，或文员记了节假日）先归一类；
 * 一张卡没有的旷工是没来，有卡的缺卡是忘打卡，再看迟到早退，剩下有旷工的归旷工，其余是别的工时差。
 */
export function regularCause(day: Day): RegularCause {
  if (day.ourDayKind == null || day.ourDayKind !== 0 || ((day.issues ?? 0) & DAY_ISSUE.Holiday) !== 0) return "offday";
  const absent = (day.ourAbsentMinutes ?? 0) > 0;
  if (absent && (day.ourPunchCount ?? 0) === 0) return "absent";
  if (((day.ourIssueFlags ?? 0) & (ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut)) !== 0) return "missing";
  if ((day.ourLateMinutes ?? 0) > 0 || (day.ourEarlyLeaveMinutes ?? 0) > 0) return "late";
  return absent ? "absent" : "other";
}

export const REGULAR_CAUSE_KEYS: Record<RegularCause, string> = {
  missing: "App::FrontlineRegular:CauseMissing",
  late: "App::FrontlineRegular:CauseLate",
  absent: "App::FrontlineRegular:CauseAbsent",
  offday: "App::FrontlineRegular:CauseOffDay",
  other: "App::FrontlineRegular:CauseOther",
};

/** 请假差异按哪一侧缺、差在哪分：无假单（文员有假、系统没有）、文员没记、假别不同、时长不同。 */
export const LEAVE_CAUSES = ["noslip", "clerkmiss", "type", "duration"] as const;
export type LeaveCause = (typeof LEAVE_CAUSES)[number];

export function leaveCause(day: Day): LeaveCause {
  const issues = day.issues ?? 0;
  if (leaveSlipMissing(day)) return "noslip";
  if ((issues & DAY_ISSUE.ClerkLeaveMissing) !== 0) return "clerkmiss";
  if ((issues & (DAY_ISSUE.PersonalLeave | DAY_ISSUE.OtherLeave)) !== 0) return "type";
  return "duration";
}

export const LEAVE_CAUSE_KEYS: Record<LeaveCause, string> = {
  noslip: "App::FrontlineLeave:CauseNoSlip",
  clerkmiss: "App::FrontlineLeave:CauseClerkMiss",
  type: "App::FrontlineLeave:CauseType",
  duration: "App::FrontlineLeave:CauseDuration",
};

/** 后端 ClerkMarks 里折请假时长的符号（同 FrontlineComparer.LeaveMarks，公假不折）。 */
export const CLERK_LEAVE_MARK_KEYS: [number, string][] = [
  [1, "App::FrontlineLeave:MarkPersonal"],
  [2, "App::FrontlineLeave:MarkCompensatory"],
  [16, "App::FrontlineLeave:MarkSeniority"],
];

/** 文员这天记的假：符号对应的词条与折出的小时；没写请假符号为 undefined。 */
export function clerkLeave(day: Day): { keys: string[]; hours: number } | undefined {
  const keys = CLERK_LEAVE_MARK_KEYS.filter(([bit]) => ((day.theirMarks ?? 0) & bit) !== 0).map(([, key]) => key);
  if (keys.length === 0) return undefined;
  return { keys, hours: day.theirLeaveHours ?? 0 };
}

/** 系统这天的假：各假别与合计小时；没有请假为 undefined。 */
export function systemLeave(day: Day): { types: number[]; hours: number } | undefined {
  const leaves = (day.ourLeaves ?? []).filter((l) => (l.minutes ?? 0) > 0);
  if (leaves.length === 0) return undefined;
  return { types: leaves.map((l) => l.leaveType ?? -1), hours: leaves.reduce((sum, l) => sum + (l.minutes ?? 0), 0) / 60 };
}

/** 一组逐日行按原因数待处理的天：概况块的标签与筛选下拉的计数同一个口径。 */
export function causeCounts<C extends string>(rows: DayRow[], causeOf: (day: Day) => C): Map<C, number> {
  const counts = new Map<C, number>();
  for (const row of rows) {
    if (row.state !== "pending") continue;
    const cause = causeOf(row.day);
    counts.set(cause, (counts.get(cause) ?? 0) + 1);
  }
  return counts;
}

/**
 * 某个标签的逐日行：只留带这几类差异的天，以及选过、差异已消掉的天（供解除）。
 * 选过的天按原来的差异归不到标签，就只在它还有这几类差异时列出。
 */
export function tabRows(people: Person[], mask: number): DayRow[] {
  return dayRows(people).filter((row) => ((row.day.issues ?? 0) & mask) !== 0);
}

/** 综合标签的人：默认只看有待处理天的；姓名、账号、部门按包含匹配。 */
export function filterWorkbenchPeople(
  people: WorkbenchPerson[],
  filter: { pendingOnly: boolean; keyword: string; payType?: number },
): WorkbenchPerson[] {
  const keyword = filter.keyword.trim();
  return people.filter(
    (p) =>
      (!filter.pendingOnly || (p.pendingDays ?? 0) > 0) &&
      (filter.payType === undefined || p.payType === filter.payType) &&
      (!keyword || [p.name, p.weComAccount, p.department].some((v) => (v ?? "").includes(keyword))),
  );
}

/** 个人详情的上一人、下一人：按综合标签的顺序。 */
export function neighbours<T extends { employeeId?: string }>(list: T[], employeeId: string): { prev?: T; next?: T } {
  const i = list.findIndex((p) => p.employeeId === employeeId);
  if (i < 0) return {};
  return { prev: list[i - 1], next: list[i + 1] };
}

export type CellState = "pending" | "decided" | "agree" | "none" | "unknown";

/** 月历一格三行：正班、加班、假勤，各是「文员·系统」的小时；没有文员表的人文员一侧为空。 */
export type CalendarCell = {
  date: string;
  regular: { clerk?: number | null; system?: number };
  overtime: { clerk?: number | null; system?: number };
  leave: { clerk?: string; system: number };
  state: CellState;
  lines: CalendarLines;
  day?: Day;
  overtimeRow?: OvertimeRow;
};

/** 月历一行的状态：只有差的那一行上色，待处理标橙、已定标绿；unknown 是加班核对还没取到，不能当成一致。 */
export type LineState = "pending" | "decided" | "same" | "unknown";

/**
 * 月历三行各自怎么写：
 * 正班差时写「系 x ≠ 文员」；加班按三方分类写不同的那一方、各不相同或无申请；
 * 请假分无假单（文员记了、系统没有）、文员没记（系统有、文员没记）、其余不一致（时长或假别）。
 */
export type CalendarLines = {
  regular: { state: LineState; differs: boolean };
  overtime: { state: LineState; kind: "none" | "same" | "odd" | "allDiffer" | "unrequested" | "unknown"; odd?: OvertimeSource; oddMinutes?: number; majority?: number };
  leave: { state: LineState; kind: "none" | "same" | "slipMissing" | "clerkMissing" | "differs" };
};

function frontlineLine(day: Day | undefined, mask: number): LineState {
  if (!day || ((day.issues ?? 0) & mask) === 0) return "same";
  return (day.decision ?? 0) !== 0 ? "decided" : dayState(day) === "pending" ? "pending" : "same";
}

/** 一格三行的状态与写法，见 {@link CalendarLines}。 */
export function calendarLines(day: Day | undefined, row: OvertimeRow | undefined, leaveMinutes: number, overtimeKnown = true): CalendarLines {
  const regular = frontlineLine(day, REGULAR_ISSUES);
  const leaveState = frontlineLine(day, LEAVE_ISSUES);
  const leaveDiffers = day != null && ((day.issues ?? 0) & LEAVE_ISSUES) !== 0;
  const clerkLeave = ((day?.theirMarks ?? 0) & CLERK_LEAVE_MARKS) !== 0;
  const leaveKind: CalendarLines["leave"]["kind"] = leaveDiffers
    ? leaveMinutes === 0
      ? "slipMissing"
      : !clerkLeave
        ? "clerkMissing"
        : "differs"
    : leaveMinutes > 0 || clerkLeave
      ? "same"
      : "none";

  let overtime: CalendarLines["overtime"];
  if (!overtimeKnown) overtime = { state: "unknown", kind: "unknown" };
  else if (row) {
    const state: LineState = row.pending ? "pending" : row.confirmed === true && row.basis != null ? "decided" : "same";
    const odd = overtimeOddOne(row);
    const threeWay = row.threeWay ?? OVERTIME_THREE_WAY.Agreed;
    overtime = odd
      ? { state, kind: "odd", odd: odd.source, oddMinutes: overtimeSources(row)[odd.source] ?? 0, majority: odd.majority }
      : threeWay === OVERTIME_THREE_WAY.AllDiffer
        ? { state, kind: "allDiffer" }
        : threeWay === OVERTIME_THREE_WAY.Unrequested
          ? { state, kind: "unrequested" }
          : { state, kind: "same" };
  } else overtime = { state: "same", kind: day?.ourOvertimeCounted ? "same" : "none" };

  return { regular: { state: regular, differs: regular !== "same" }, overtime, leave: { state: leaveState, kind: leaveKind } };
}

/** 闭区间内每个日历日，yyyy-MM-dd，按 UTC 走避免夏令时偏一天。 */
export function datesBetween(from: string, to: string): string[] {
  const out: string[] = [];
  const end = new Date(`${to.slice(0, 10)}T00:00:00Z`).getTime();
  for (let t = new Date(`${from.slice(0, 10)}T00:00:00Z`).getTime(); t <= end; t += 86_400_000)
    out.push(new Date(t).toISOString().slice(0, 10));
  return out;
}

/** 后端 ClerkMarks 里算请假的位：事假、调休、公假、年资假。 */
const CLERK_LEAVE_MARKS = 1 | 2 | 4 | 16;
const MARK = { personal: 1, compensatory: 2, seniority: 16 } as const;

/**
 * 文员记了系统要比的请假、系统这天却没有请假：事假 ⊙、司龄假 ◎ 总要比，调休 ◆ 只在工作日比；
 * 公假 ◇ 系统没有对应假别，不比。与后端逐日比对同一口径，定过的天后端消掉了差异，靠它认出当时差在假勤。
 */
export function clerkLeaveUnmatched(day: Day): boolean {
  if ((day.ourLeaves ?? []).some((l) => (l.minutes ?? 0) > 0)) return false;
  const marks = day.theirMarks ?? 0;
  const workday = day.ourDayKind === 0;
  return (marks & (MARK.personal | MARK.seniority)) !== 0 || ((marks & MARK.compensatory) !== 0 && workday);
}

/**
 * 一个人的月历：文员一侧取一线对账（这个人在各份文员表里的天，同一天以有差异的那份为准），
 * 加班系统一侧取加班核对的计入分钟（没开核对时取对账里的打卡加班）。
 * 加班核对没取到（undefined）时加班一侧不明，没有别的待处理的格子也不明。
 * 格子状态：有待处理（对账没定或加班待核）为 pending；有过处理为 decided；否则有数据为 agree。
 */
export function personCalendar(dates: string[], people: Person[], overtime: OvertimeRow[] | undefined): CalendarCell[] {
  const days = new Map<string, Day>();
  for (const person of people)
    for (const day of person.days ?? []) {
      if (!day.date) continue;
      const seen = days.get(day.date);
      if (!seen || ((seen.issues ?? 0) === 0 && (day.issues ?? 0) !== 0)) days.set(day.date, day);
    }
  const rows = new Map((overtime ?? []).map((r) => [r.date?.slice(0, 10) ?? "", r]));
  return dates.map((date): CalendarCell => {
    const day = days.get(date);
    const row = rows.get(date);
    const leaveMinutes = (day?.ourLeaves ?? []).reduce((sum, l) => sum + (l.minutes ?? 0), 0);
    const clerkLeave = ((day?.theirMarks ?? 0) & CLERK_LEAVE_MARKS) !== 0 ? (day?.theirText ?? undefined) : undefined;
    const frontlinePending = day ? dayState(day) === "pending" : false;
    const frontlineDecided = (day?.decision ?? 0) !== 0;
    const overtimePending = row?.pending ?? false;
    const overtimeDecided = row?.confirmed === true && row.basis != null;
    const state: CellState =
      frontlinePending || overtimePending
        ? "pending"
        : !overtime
          ? "unknown"
          : frontlineDecided || overtimeDecided
            ? "decided"
            : day || row
              ? "agree"
              : "none";
    return {
      date,
      regular: { clerk: day?.theirHours, system: day?.ourHours },
      overtime: {
        clerk: day?.theirEffectiveOvertime,
        system: !overtime ? undefined : row ? (row.effectiveMinutes ?? 0) / 60 : day?.ourOvertimeCounted ? day.ourOvertimeHours : undefined,
      },
      leave: { clerk: clerkLeave, system: leaveMinutes / 60 },
      state,
      lines: calendarLines(day, row, leaveMinutes, overtime !== undefined),
      day,
      overtimeRow: row,
    };
  });
}

/** 本人下一个 / 上一个待处理日，抽屉底部用。 */
export function adjacentPending(cells: CalendarCell[], date: string): { prev?: string; next?: string } {
  const pending = cells.filter((c) => c.state === "pending").map((c) => c.date);
  return {
    prev: [...pending].reverse().find((d) => d < date),
    next: pending.find((d) => d > date),
  };
}

/** 按人分组时每人前面的一行：本人在这张表里的天数、待处理天数。 */
export type DayGroupHead = { count: number; pending: number };
export type DayTableRow = DayRow & { group?: DayGroupHead };

/**
 * 逐日行按人分组：每人前面插一行人头，人按待处理天数从多到少、再按姓名排，本人的天按日期排。
 * HR 多半一个人一个人跟文员核对，同一人的差异常出自同一原因，放在一起才好一次定。
 */
export function groupDayRows(rows: DayRow[]): DayTableRow[] {
  const byEmployee = new Map<string, DayRow[]>();
  for (const row of rows) {
    const list = byEmployee.get(row.employeeId);
    if (list) list.push(row);
    else byEmployee.set(row.employeeId, [row]);
  }
  const groups = [...byEmployee.values()].map((own) => ({
    own: [...own].sort((a, b) => (a.day.date ?? "").localeCompare(b.day.date ?? "")),
    pending: own.filter((r) => r.state === "pending").length,
  }));
  groups.sort((a, b) => b.pending - a.pending || a.own[0].name.localeCompare(b.own[0].name, "zh-Hans-CN"));
  return groups.flatMap(({ own, pending }) => [
    { ...own[0], id: `group|${own[0].employeeId}`, group: { count: own.length, pending } },
    ...own,
  ]);
}

/**
 * 把本地行切成翻页单位：带 `group` 的人头行连同其后的逐日行算一个单位，按人翻页，一个人的天不会被拆到两页；
 * 没有人头行时一行一个单位。
 */
export function pageUnits<T extends { group?: unknown }>(rows: T[]): T[][] {
  const units: T[][] = [];
  for (const row of rows) {
    if (row.group || units.length === 0 || !units[units.length - 1][0].group) units.push([row]);
    else units[units.length - 1].push(row);
  }
  return units;
}

/** 首卡到末卡的分钟数；少于两张卡没有跨度。 */
export function punchSpanMinutes(first: string | null | undefined, last: string | null | undefined): number | null {
  if (!first || !last) return null;
  const minutes = Math.round((new Date(last).getTime() - new Date(first).getTime()) / 60000);
  return minutes > 0 ? minutes : null;
}

/** 系统这天记下的、可能解释文员与系统差在哪的事实；只陈述系统记了什么，不断言因果。 */
export type SystemFact =
  | { kind: "noSchedule" | "mismatchPending" | "missingCheckIn" | "missingCheckOut" | "noPunch" }
  | { kind: "offDay"; dayKind: number }
  | { kind: "late" | "earlyLeave" | "absent"; minutes: number }
  | { kind: "leave"; leaveType?: number; minutes: number };

const FLAG_MISSING_CHECK_IN = 4;
const FLAG_MISSING_CHECK_OUT = 8;

export function systemFacts(day: Day): SystemFact[] {
  const facts: SystemFact[] = [];
  if (day.ourDayKind == null) facts.push({ kind: "noSchedule" });
  else if (day.ourDayKind !== 0) facts.push({ kind: "offDay", dayKind: day.ourDayKind });
  if (day.ourPending) facts.push({ kind: "mismatchPending" });
  if ((day.ourLateMinutes ?? 0) > 0) facts.push({ kind: "late", minutes: day.ourLateMinutes ?? 0 });
  if ((day.ourEarlyLeaveMinutes ?? 0) > 0) facts.push({ kind: "earlyLeave", minutes: day.ourEarlyLeaveMinutes ?? 0 });
  const flags = day.ourIssueFlags ?? 0;
  if (flags & FLAG_MISSING_CHECK_IN) facts.push({ kind: "missingCheckIn" });
  if (flags & FLAG_MISSING_CHECK_OUT) facts.push({ kind: "missingCheckOut" });
  if ((day.ourAbsentMinutes ?? 0) > 0) {
    facts.push({ kind: "absent", minutes: day.ourAbsentMinutes ?? 0 });
    if ((day.ourPunchCount ?? 0) === 0) facts.push({ kind: "noPunch" });
  }
  for (const leave of day.ourLeaves ?? [])
    if ((leave.minutes ?? 0) > 0) facts.push({ kind: "leave", leaveType: leave.leaveType, minutes: leave.minutes ?? 0 });
  return facts;
}

/** 后端的正班工时取到 0.1 小时，按分钟比时留半个刻度的余量。 */
const HOURS_ROUNDING_SLACK_MINUTES = 3;

/**
 * 系统记的迟到、早退、旷工、请假加起来，对不上文员与系统的正班差时为 true——这时不能把它们说成差异的原因。
 * 缺卡、没排班、非工作日、班次不符少掉的工时算不出分钟数，有这些事实时不判。
 */
export function regularGapUnexplained(day: Day, facts: SystemFact[]): boolean {
  if (day.theirHours == null) return false;
  const gap = Math.round((day.theirHours - (day.ourHours ?? 0)) * 60);
  if (Math.abs(gap) < HOURS_ROUNDING_SLACK_MINUTES) return false;
  let known = 0;
  for (const fact of facts) {
    if (fact.kind === "late" || fact.kind === "earlyLeave" || fact.kind === "absent" || fact.kind === "leave") known += fact.minutes;
    else if (fact.kind !== "noPunch") return false;
  }
  return Math.abs(gap - known) > HOURS_ROUNDING_SLACK_MINUTES;
}

export type OvertimeSource = "clerk" | "request" | "system";

/**
 * 加班三方：文员表、申请、打卡算出的数（分钟），缺的一方为空。
 * 系统一方取打卡算出的数而不是计入数：没申请的天核对前计入数暂记 0，拿它比会把差额算成文员表的全部。
 */
export function overtimeSources(row: OvertimeRow): Record<OvertimeSource, number | null> {
  return {
    clerk: row.clerkMinutes ?? null,
    request: row.hasRequest && row.requestedMinutes != null ? row.requestedMinutes : null,
    system: row.systemMinutes ?? 0,
  };
}

/** 加班差多少分钟：在场各方最大与最小之差；只有一方或都一样为 0。 */
export function overtimeGapMinutes(row: OvertimeRow): number {
  const present = Object.values(overtimeSources(row)).filter((m): m is number => m != null);
  return present.length < 2 ? 0 : Math.max(...present) - Math.min(...present);
}

/** 一个人几天合计多多少、少多少小时；多和少分开加，一天多一天少不互相抵掉。 */
export type GapTotal = { more: number; less: number };

/** 逐对比到 0.1 小时再加，合计与展开后逐天写的差一样。 */
export function gapTotal(pairs: [value: number, other: number][]): GapTotal {
  let [more, less] = [0, 0];
  for (const [value, other] of pairs) {
    const gap = Math.round(value * 10) - Math.round(other * 10);
    if (gap > 0) more += gap;
    else less -= gap;
  }
  return { more: more / 10, less: less / 10 };
}

/** 正班待处理的天系统比文员多、少多少；文员只写了符号没写小时的天没法比，不算。 */
export function regularGapTotal(rows: DayRow[]): GapTotal {
  return gapTotal(rows.filter((r) => r.state === "pending" && r.day.theirHours != null).map((r) => [r.day.ourHours ?? 0, r.day.theirHours ?? 0]));
}

/** 加班待处理的天系统比文员多、少多少（没有文员数的比申请）；文员与系统一样、只有申请不同的天，另计申请多、少多少。 */
export function overtimeGapTotals(rows: OvertimeRow[]): { system: GapTotal; request: GapTotal } {
  const system: [number, number][] = [];
  const request: [number, number][] = [];
  for (const row of rows) {
    if (!row.pending) continue;
    const s = overtimeSources(row);
    const own = (s.system ?? 0) / 60;
    if (row.threeWay === OVERTIME_THREE_WAY.RequestDiffers) request.push([(s.request ?? 0) / 60, own]);
    else {
      const other = s.clerk ?? s.request;
      if (other != null) system.push([own, other / 60]);
    }
  }
  return { system: gapTotal(system), request: gapTotal(request) };
}

/** 照后端 JcStack.Attendance.Settlement.OvertimeThreeWay。 */
export const OVERTIME_THREE_WAY = { Agreed: 0, RequestDiffers: 1, ClerkDiffers: 2, SystemDiffers: 3, AllDiffer: 4, Unrequested: 5 } as const;

/** 两方一致时不同的那一方。 */
export const ODD_SOURCE: Partial<Record<number, OvertimeSource>> = {
  [OVERTIME_THREE_WAY.RequestDiffers]: "request",
  [OVERTIME_THREE_WAY.ClerkDiffers]: "clerk",
  [OVERTIME_THREE_WAY.SystemDiffers]: "system",
};

/**
 * 两方一致只有一方不同时（分类取后端 ThreeWay），指出是哪一方、比另两方多（正）或少（负）多少分钟，以及另两方的数；否则为空。
 */
export function overtimeOddOne(row: OvertimeRow): { source: OvertimeSource; minutes: number; majority: number } | null {
  const source = ODD_SOURCE[row.threeWay ?? -1];
  if (!source) return null;
  const s = overtimeSources(row);
  const majority = s[source === "system" ? "clerk" : "system"] ?? 0;
  return { source, minutes: (s[source] ?? 0) - majority, majority };
}

const BASIS_OF_SOURCE: Record<OvertimeSource, number> = { system: 0, request: 1, clerk: 3 };

/**
 * 「照多数定」的依据：申请不同、文员不同照系统；系统不同照文员（文员与申请一样多）。
 * 只给一方不同的三类，各不相同、无申请没有多数，返回空——这两类只能逐天定。
 */
export function majorityBasis(threeWay: number | undefined): number | undefined {
  if (threeWay === OVERTIME_THREE_WAY.RequestDiffers || threeWay === OVERTIME_THREE_WAY.ClerkDiffers) return BASIS_OF_SOURCE.system;
  if (threeWay === OVERTIME_THREE_WAY.SystemDiffers) return BASIS_OF_SOURCE.clerk;
  return undefined;
}

/** 照多数时一致的两方，按文员、申请、系统排。 */
/** 三方的摆放顺序：系统在前。 */
export const SOURCE_ORDER = ["system", "request", "clerk"] as const;

export function majoritySources(threeWay: number | undefined): OvertimeSource[] {
  const odd = ODD_SOURCE[threeWay ?? -1];
  return odd ? SOURCE_ORDER.filter((s) => s !== odd) : [];
}

export type OvertimeChoice = { basis: number; sources: OvertimeSource[]; minutes: number };

/**
 * 列表里一天的选项：在场各方一个按钮，按显示的 0.1 小时一样多的合成一个（与后端涉及文员的比法一致）。
 * 按系统、申请、文员排，系统在前：以我们系统算出的数为先。合成的按钮含系统时依据记系统，否则记文员。
 */
export function overtimeChoices(row: OvertimeRow): OvertimeChoice[] {
  const s = overtimeSources(row);
  const choices: OvertimeChoice[] = [];
  for (const source of SOURCE_ORDER) {
    const minutes = s[source];
    if (minutes == null) continue;
    const same = choices.find((c) => Math.round(c.minutes / 6) === Math.round(minutes / 6));
    if (same) same.sources.push(source);
    else choices.push({ basis: BASIS_OF_SOURCE[source], sources: [source], minutes });
  }
  for (const choice of choices)
    if (!choice.sources.includes("system") && choice.sources.includes("clerk")) choice.basis = BASIS_OF_SOURCE.clerk;
  return choices;
}

/** 加班页签的状态筛选，记在 `State`；留空为全部。 */
export const OVERTIME_STATES = ["pending", "requestDiffers", "clerkDiffers", "systemDiffers", "allDiffer", "unrequested", "agreed", "decided"] as const;

const THREE_WAY_OF_STATE: Record<string, number> = {
  requestDiffers: OVERTIME_THREE_WAY.RequestDiffers,
  clerkDiffers: OVERTIME_THREE_WAY.ClerkDiffers,
  systemDiffers: OVERTIME_THREE_WAY.SystemDiffers,
  allDiffer: OVERTIME_THREE_WAY.AllDiffer,
  unrequested: OVERTIME_THREE_WAY.Unrequested,
};

/** 状态筛选对应的接口参数：分类只看待核对的天；三方一致是不用核对、没人定过的天；已核对是有人定过的天。 */
export function overtimeStateParams(state: string): { Pending?: boolean; Agreed?: boolean; Decided?: boolean; ThreeWay?: 0 | 1 | 2 | 3 | 4 | 5 } {
  if (state === "pending") return { Pending: true };
  if (state === "agreed") return { Agreed: true };
  if (state === "decided") return { Decided: true };
  const threeWay = THREE_WAY_OF_STATE[state];
  return threeWay === undefined ? {} : { ThreeWay: threeWay as 0 | 1 | 2 | 3 | 4 | 5 };
}

/** 状态筛选对应的三方分类；不是分类的状态为空。 */
export function threeWayOfState(state: string): number | undefined {
  return THREE_WAY_OF_STATE[state];
}

/** 分钟写成一位小数的小时（「2.5」）：三方并排时数位对齐，不带单位。 */
export function tenthHours(minutes: number): string {
  return (Math.round(minutes / 6) / 10).toFixed(1);
}

/** 综合标签的一块：待处理多少天、多少人，待处理的天按差异分好的数（一天可有几类差异），有差异的天里定过几天。 */
export function tabTile<C extends string>(rows: DayRow[], causeOf: (day: Day) => C, causes: readonly C[]) {
  const pending = rows.filter((r) => r.state === "pending");
  const decided = rows.filter((r) => r.state === "useClerk" || r.state === "keepSystem").length;
  const counts = causeCounts(rows, causeOf);
  return {
    pendingDays: pending.length,
    people: new Set(pending.map((r) => r.employeeId)).size,
    causes: causes.map((cause) => ({ cause, count: counts.get(cause) ?? 0 })).filter((c) => c.count > 0),
    decided,
    total: pending.length + decided,
  };
}

export type MonthSource = "system" | "request" | "clerk";

/**
 * 月合计里哪一方不同，比到显示的 0.1 小时。两方（正班、请假）不一样时标系统；
 * 三方（加班）里两方一样标另一方，各不相同标系统。没有文员表的一方不参与比。
 */
export function monthOdd(values: Partial<Record<MonthSource, number | null | undefined>>): MonthSource | undefined {
  const present = (Object.entries(values) as [MonthSource, number | null | undefined][])
    .filter(([, v]) => v != null)
    .map(([k, v]) => [k, Math.round((v as number) * 10)] as const);
  if (present.length < 2 || present.every(([, v]) => v === present[0][1])) return undefined;
  if (present.length === 3) {
    for (const [source, value] of present) {
      const [a, b] = present.filter(([other]) => other !== source);
      if (a[1] === b[1] && a[1] !== value) return source;
    }
  }
  return "system";
}

/** 本地时刻（yyyy-MM-ddTHH:mm）距这天零点的分钟；跨日的卡记成 24 点以后。 */
function minutesFromDay(local: string, date: string): number {
  const days = Math.round((Date.parse(`${local.slice(0, 10)}T00:00:00Z`) - Date.parse(`${date.slice(0, 10)}T00:00:00Z`)) / 86_400_000);
  return days * 1440 + Number(local.slice(11, 13)) * 60 + Number(local.slice(14, 16));
}

/** TimeSpan 文本（"20:00:00"、"1.02:00:00"）距这天零点的分钟。 */
function spanMinutes(value: string): number {
  const dot = value.indexOf(".");
  const days = dot >= 0 && dot < value.indexOf(":") ? Number(value.slice(0, dot)) : 0;
  const clock = days > 0 ? value.slice(dot + 1) : value;
  return days * 1440 + Number(clock.slice(0, 2)) * 60 + Number(clock.slice(3, 5));
}

/**
 * 当天最后一张卡比加班申请的结束晚多少分钟：正数是超出申请、负数是早走。
 * 不设阈值，差多少就是多少；结束不晚于开始的申请按跨日算。没有申请或没有卡为空。
 */
export function overtimeEndGap(row: OvertimeRow): number | null {
  if (!row.hasRequest || !row.requestedEndTime || !row.lastPunchLocal || !row.date) return null;
  let end = spanMinutes(row.requestedEndTime);
  if (row.requestedStartTime && end <= spanMinutes(row.requestedStartTime)) end += 1440;
  return minutesFromDay(row.lastPunchLocal, row.date) - end;
}
