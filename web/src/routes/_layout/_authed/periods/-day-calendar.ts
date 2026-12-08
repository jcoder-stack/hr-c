import type {
  JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as MachineDayDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";
import { dayOfWeek } from "@/components/attendance/time";
import { DAY_KIND } from "@/routes/_layout/_authed/schedules/-roster";
import { clockText, compactDuration, duration, hasPunches, ISSUE_KEYS, MACHINE_ISSUE, spanText } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";

export type DaySeverity = "issue" | "warning" | "leave" | "ok" | "rest" | "pending";

/** 严重度 → StatusBadge 色调，日历格与图例共用同一套 status-* token。 */
export const SEVERITY_TONE: Record<DaySeverity, Status> = {
  issue: "error",
  warning: "warning",
  leave: "info",
  ok: "success",
  rest: "neutral",
  pending: "neutral",
};

/** 旷工、两种缺卡、班次与打卡不符：这几位是「这天的数据站不住」，其余位（迟到、早退）只是扣分项；
 *  后端以后新增的任何异常位都落到 warning 而不是悄悄当成正常。 */
const ISSUE_MASK = 4 | 8 | 16 | 32;

const REST_KINDS: number[] = [
  DAY_KIND.RestDay,
  DAY_KIND.PublicHoliday,
  DAY_KIND.CompanyHoliday,
  DAY_KIND.CompensatoryRest,
  DAY_KIND.PaidRestDay,
];

/** 休息日、法定假日、公司假日、两种调休：这几种日子都不该上班。 */
export function isRestKind(kind: number | undefined): boolean {
  return REST_KINDS.includes(kind ?? DAY_KIND.ScheduledWorkday);
}

/**
 * 一天的严重度，按 issue → warning → leave → rest → pending → ok 逐级判定：
 * 越靠前的问题越需要 HR 处理，先命中即返回，所以「既迟到又请假」算 warning。
 * MCP 的 hrc_get_employee_period 在 mcp/hrc_mcp/days.py（day_severity）里照抄了这套判定，改这里要同步改那边。
 */
export function daySeverity(day: DayDto): DaySeverity {
  const flags = day.issueFlags ?? 0;
  if ((flags & ISSUE_MASK) !== 0) return "issue";
  if (flags !== 0 || (day.lateMinutes ?? 0) > 0 || (day.earlyLeaveMinutes ?? 0) > 0) {
    return "warning";
  }
  if (
    (day.leaveMinutes ?? 0) > 0 ||
    (day.outingMinutes ?? 0) > 0 ||
    (day.businessTripMinutes ?? 0) > 0
  ) {
    return "leave";
  }
  if (isRestKind(day.kind)) return "rest";
  if (!day.calculated) return "pending";
  return "ok";
}

/** 汇总卡上能点的那几项：点了之后日历只留下命中的天。 */
/** `offSchedule` 是还没核对的「没排班有打卡」，`shiftMismatch` 是班次与打卡不符：这两项点亮后可以就地处理。 */
export type DayFocus = "leave" | "late" | "early" | "missing" | "offSchedule" | "shiftMismatch";

const MISSING_PUNCH_MASK = 4 | 8;
const SHIFT_MISMATCH = 32;

/**
 * 这一天算不算在某一项里。按那一项自己的数判，不按严重度：「既迟到又请假」的天严重度是 warning，
 * 但它既在迟到的次数里也在请假的天数里，点哪一项都该亮。
 */
export function matchesDayFocus(day: DayDto, focus: DayFocus): boolean {
  switch (focus) {
    case "leave":
      return (day.leaveMinutes ?? 0) > 0;
    case "late":
      return (day.lateMinutes ?? 0) > 0;
    case "early":
      return (day.earlyLeaveMinutes ?? 0) > 0;
    case "missing":
      return ((day.issueFlags ?? 0) & MISSING_PUNCH_MASK) !== 0;
    case "offSchedule":
      return day.offSchedule != null && day.offSchedule.review == null;
    case "shiftMismatch":
      return ((day.issueFlags ?? 0) & SHIFT_MISMATCH) !== 0;
  }
}

type Translate = (key: string, ...args: unknown[]) => string;

/**
 * 加班打卡在一天里的文字：有异常写原因，否则写起止与时长。
 * 没有规则的组本来就不统计、没有卡也没有异常的天，都返回 null，不占一行。
 */
export function machineDayText(day: MachineDayDto, L: Translate): string | null {
  const issue = day.issue ?? 0;
  if (issue === MACHINE_ISSUE.NoRule) return null;
  const issueKey = ISSUE_KEYS[issue];
  if (issueKey) return L("App::OvertimeMachine:CellLine", L(issueKey));
  const minutes = day.minutes ?? 0;
  if (minutes <= 0) return null;
  const units = { hour: L("App::UnitHour"), minute: L("App::UnitMinute") };
  const deducted = day.lunchMinutes
    ? L("App::ListSeparator") + L("App::OvertimeMachine:LunchDeducted", duration(day.lunchMinutes, units))
    : "";
  const length =
    L("App::OvertimeMachine:BothDurations", duration(day.thresholdMinutes ?? 0, units), duration(minutes, units)) + deducted;
  if (!day.startTime || !day.endTime) return L("App::OvertimeMachine:CellLine", length);
  return L("App::OvertimeMachine:DayLine", spanText(day.startTime, day.endTime, day.date ?? "", L("App::NextDay")), length);
}

/** 当天归属的全部加班卡，次日凌晨的带次日字样；不看有没有算出时长，没有卡返回 null。 */
export function machinePunchesText(day: MachineDayDto | undefined, L: Translate): string | null {
  if (!day || !hasPunches(day)) return null;
  const nextDay = L("App::NextDay");
  return L(
    "App::OvertimeMachine:PunchesLine",
    (day.punches ?? []).map((punch) => clockText(punch, day.date ?? "", nextDay)).join(L("App::ListSeparator")),
  );
}

/** 休息日在加班机上有加班分钟：格子改用休息日加班的底色。只看日结果的严重度，不改它。 */
export function isRestMachineOvertime(machine: MachineDayDto | undefined, severity: DaySeverity): boolean {
  return severity === "rest" && (machine?.minutes ?? 0) > 0;
}

export interface MachineBadge {
  text: string;
  tone: "info" | "warning";
}

/** 格子右上角的加班打卡角标：有分钟写时长，有异常写「异常」，没有规则的组不挂。 */
export function machineBadge(machine: MachineDayDto | undefined, L: Translate): MachineBadge | null {
  if (!machine) return null;
  const issue = machine.issue ?? MACHINE_ISSUE.None;
  if (issue === MACHINE_ISSUE.NoRule) return null;
  if (issue !== MACHINE_ISSUE.None) return { text: L("App::OvertimeMachine:DayBadgeIssue"), tone: "warning" };
  const minutes = machine.minutes ?? 0;
  return minutes > 0 ? { text: L("App::OvertimeMachine:DayBadge", compactDuration(minutes)), tone: "info" } : null;
}

export interface MachineDuration {
  totalMinutes: number;
  weekdayMinutes: number;
  weekdayDays: number;
  weekendMinutes: number;
  weekendDays: number;
}

/** 有效时长1 受最晚卡门槛影响，有效时长2 是实际分钟。 */
export interface MachineFigures {
  valid1: MachineDuration;
  valid2: MachineDuration;
}

/** 加班打卡的合计，按日期的星期几分，与月报加班的「周一至周五、周六日」同一分法；没有加班分钟返回 null。 */
export function machineFigures(days: Iterable<MachineDayDto>): MachineFigures | null {
  const list = [...days];
  const valid2 = sumDuration(list, (day) => day.minutes ?? 0);
  return valid2.totalMinutes > 0 ? { valid1: sumDuration(list, (day) => day.thresholdMinutes ?? 0), valid2 } : null;
}

function sumDuration(days: MachineDayDto[], minutesOf: (day: MachineDayDto) => number): MachineDuration {
  const figures = { totalMinutes: 0, weekdayMinutes: 0, weekdayDays: 0, weekendMinutes: 0, weekendDays: 0 };
  for (const day of days) {
    const minutes = minutesOf(day);
    if (minutes <= 0 || !day.date) continue;
    const dow = dayOfWeek(day.date);
    figures.totalMinutes += minutes;
    if (dow === 0 || dow === 6) {
      figures.weekendMinutes += minutes;
      figures.weekendDays++;
    } else {
      figures.weekdayMinutes += minutes;
      figures.weekdayDays++;
    }
  }
  return figures;
}

/** 没算出加班分钟的天按原因归拢，原因按码表顺序、日期升序。 */
export function machineIssueDates(days: Iterable<MachineDayDto>): { issue: number; dates: string[] }[] {
  const byIssue = new Map<number, string[]>();
  for (const day of days) {
    const issue = day.issue ?? MACHINE_ISSUE.None;
    if (issue === MACHINE_ISSUE.None || !day.date) continue;
    byIssue.set(issue, [...(byIssue.get(issue) ?? []), day.date]);
  }
  return [...byIssue.entries()]
    .sort(([a], [b]) => a - b)
    .map(([issue, dates]) => ({ issue, dates: dates.sort() }));
}
