import type { QueryClient } from "@tanstack/react-query";
import type {
  JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as DayDto,
} from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";
import { formatMinutes } from "@/components/attendance/time";

/** 照后端 JcStack.Attendance.OvertimeMachine.OvertimeMachineIssue。 */
export const MACHINE_ISSUE = {
  None: 0,
  NoSchedule: 1,
  NoRule: 2,
  NotEmployed: 3,
  SinglePunchOnRestDay: 4,
  OnlyBeforeStart: 5,
} as const;

export const ISSUE_KEYS: Record<number, string> = {
  [MACHINE_ISSUE.NoSchedule]: "App::OvertimeMachineIssue:NoSchedule",
  [MACHINE_ISSUE.NoRule]: "App::OvertimeMachineIssue:NoRule",
  [MACHINE_ISSUE.NotEmployed]: "App::OvertimeMachineIssue:NotEmployed",
  [MACHINE_ISSUE.SinglePunchOnRestDay]: "App::OvertimeMachineIssue:SinglePunchOnRestDay",
  [MACHINE_ISSUE.OnlyBeforeStart]: "App::OvertimeMachineIssue:OnlyBeforeStart",
};

/** 每种原因的含义与处理办法。 */
export const ISSUE_HINT_KEYS: Record<number, string> = {
  [MACHINE_ISSUE.NoSchedule]: "App::OvertimeMachineIssueHint:NoSchedule",
  [MACHINE_ISSUE.NoRule]: "App::OvertimeMachineIssueHint:NoRule",
  [MACHINE_ISSUE.NotEmployed]: "App::OvertimeMachineIssueHint:NotEmployed",
  [MACHINE_ISSUE.SinglePunchOnRestDay]: "App::OvertimeMachineIssueHint:SinglePunchOnRestDay",
  [MACHINE_ISSUE.OnlyBeforeStart]: "App::OvertimeMachineIssueHint:OnlyBeforeStart",
};

/** 没有规则的组本来就不统计，不算异常，不用提醒色。 */
export function issueTone(issue: number): Status {
  return issue === MACHINE_ISSUE.NoRule ? "neutral" : "warning";
}

/** 小时只在显示时由分钟换算，合计一律先加分钟。 */
export function hours(minutes: number): string {
  return (minutes / 60).toFixed(2);
}

/** 预计月底时长；后端没做推测（不是当月、已达标、没有目标等）时为空，写破折号。 */
export function projectedHours(minutes: number | null | undefined): string {
  return minutes == null ? "—" : hours(minutes);
}

/** 达标趋势的文字；后端没做推测时为空，写破折号，不能当成「预计达不到」。 */
export function trendText(
  trend: boolean | null | undefined,
  labels: { reached: string; missed: string },
): string {
  if (trend == null) return "—";
  return trend ? labels.reached : labels.missed;
}

/** 单日时长；0 分要写出来，不收成破折号，免得和「没有数」混在一起。 */
export function duration(minutes: number, units: { hour: string; minute: string }): string {
  return minutes === 0 ? `0 ${units.minute}` : formatMinutes(minutes, units);
}

/** 格子角标与主行用的短写法，精确到分、不取整：85 → 1h25m。 */
export function compactDuration(minutes: number): string {
  const h = Math.floor(minutes / 60);
  const m = minutes % 60;
  return `${h > 0 ? `${h}h` : ""}${m > 0 || h === 0 ? `${m}m` : ""}`;
}

/** 本地时间 yyyy-MM-ddTHH:mm 的时刻；归到 `date` 的凌晨卡带次日字样。 */
export function clockText(local: string, date: string, nextDay: string): string {
  const clock = local.slice(11, 16);
  return local.slice(0, 10) === date.slice(0, 10) ? clock : `${nextDay} ${clock}`;
}

export function spanText(start: string, end: string, date: string, nextDay: string): string {
  return `${clockText(start, date, nextDay)}–${clockText(end, date, nextDay)}`;
}

/** 当天有没有加班卡；不看有没有算出时长。 */
export function hasPunches(day: Pick<DayDto, "punches">): boolean {
  return (day.punches ?? []).length > 0;
}

/** 没有排班、不在职的天后端给的 isWorkday 是 false，但那不代表非工作日，不给类别。 */
export function dayKindKey(day: Pick<DayDto, "isWorkday" | "issue">): string | undefined {
  if (day.issue === MACHINE_ISSUE.NoSchedule || day.issue === MACHINE_ISSUE.NotEmployed) return undefined;
  return day.isWorkday ? "App::OvertimeMachine:Workday" : "App::OvertimeMachine:RestDay";
}

/** 导入、撤回、对应、规则变了，统计是现算的，所有加班打卡查询都要重取。 */
export function refreshOvertimeMachine(queryClient: QueryClient): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: ({ queryKey }) =>
      typeof queryKey[0] === "string" && queryKey[0].startsWith("/api/attendance/overtime-machine"),
  });
}
