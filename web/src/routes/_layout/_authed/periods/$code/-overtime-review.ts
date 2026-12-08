import type { Status } from "@/components/abp/table/status-badge";

/** 照后端 JcStack.Attendance.Settlement.OvertimeComparison。 */
export const OVERTIME_COMPARISON = { Agreed: 0, Differs: 1, Unrequested: 2 } as const;

/** 照后端 JcStack.Attendance.Settlement.OvertimeDecisionBasis。 */
export const OVERTIME_BASIS = { System: 0, Application: 1, Manual: 2, Clerk: 3 } as const;

export const COMPARISON_KEYS: Record<number, string> = {
  [OVERTIME_COMPARISON.Agreed]: "App::OvertimeReview:Agreed",
  [OVERTIME_COMPARISON.Differs]: "App::OvertimeReview:Differs",
  [OVERTIME_COMPARISON.Unrequested]: "App::OvertimeReview:Unrequested",
};

export const COMPARISON_TONE: Record<number, Status> = {
  [OVERTIME_COMPARISON.Agreed]: "success",
  [OVERTIME_COMPARISON.Differs]: "warning",
  [OVERTIME_COMPARISON.Unrequested]: "neutral",
};

export const BASIS_KEYS: Record<number, string> = {
  [OVERTIME_BASIS.System]: "App::OvertimeReview:BySystem",
  [OVERTIME_BASIS.Application]: "App::OvertimeReview:ByApplication",
  [OVERTIME_BASIS.Manual]: "App::OvertimeReview:ByManual",
  [OVERTIME_BASIS.Clerk]: "App::OvertimeReview:ByClerk",
};

export const WEEKDAY_KEYS = [
  "App::Weekday:Sun",
  "App::Weekday:Mon",
  "App::Weekday:Tue",
  "App::Weekday:Wed",
  "App::Weekday:Thu",
  "App::Weekday:Fri",
  "App::Weekday:Sat",
] as const;

/** yyyy-MM-dd 的星期几（0 = 周日），按日历日算、与时区无关。 */
export function dayOfWeek(isoDate: string): number {
  return new Date(`${isoDate.slice(0, 10)}T00:00:00Z`).getUTCDay();
}

/** 手填加班时数（小时，可带小数）换成分钟，按分钟四舍五入；空、非数、负数、超过一天都不收。 */
export function parseOvertimeHours(text: string): number | undefined {
  const trimmed = text.trim();
  if (trimmed === "" || !/^\d+(\.\d+)?$/.test(trimmed)) return undefined;
  const minutes = Math.round(Number(trimmed) * 60);
  return minutes <= 24 * 60 ? minutes : undefined;
}

/**
 * 打卡时刻的显示：后端给的是租户本地时刻（带 Z 也是本地墙钟，不再换算）。
 * 夜班的下班卡落在第二天，只显示时刻会让 HR 看成同一天的早上，所以照 HR 表的写法标「次日」；更远的日子（如前一天夜里的卡）带上月日。
 */
export function punchClock(local: string | null | undefined, date: string | undefined): { clock: string; nextDay: boolean; monthDay?: string } | undefined {
  if (!local) return undefined;
  const clock = local.slice(11, 16);
  const day = local.slice(0, 10);
  if (!date || day === date.slice(0, 10)) return { clock, nextDay: false };
  const next = new Date(`${date.slice(0, 10)}T00:00:00Z`);
  next.setUTCDate(next.getUTCDate() + 1);
  return next.toISOString().slice(0, 10) === day ? { clock, nextDay: true } : { clock, nextDay: false, monthDay: local.slice(5, 10) };
}

/** TimeSpan 文本（"18:00:00"、"1.06:00:00"）换成钟点；带天数的是次日的时刻。 */
export function timeOfDay(value: string | null | undefined): { clock: string; nextDay: boolean } | undefined {
  if (!value) return undefined;
  const dot = value.indexOf(".");
  const days = dot >= 0 && dot < value.indexOf(":") ? Number(value.slice(0, dot)) : 0;
  return { clock: (days > 0 ? value.slice(dot + 1) : value).slice(0, 5), nextDay: days > 0 };
}

/** 申请起止（TimeSpan 文本）的显示；结束早于开始时是跨日，结束时刻后标「次日」由调用方拼。 */
export function requestSpan(start: string | null | undefined, end: string | null | undefined): { start: string; end: string; nextDay: boolean } | undefined {
  const [from, to] = [timeOfDay(start), timeOfDay(end)];
  if (!from || !to) return undefined;
  return { start: from.clock, end: to.clock, nextDay: (to.nextDay && !from.nextDay) || to.clock <= from.clock };
}

/** 部门路径只留末级：一人多部门以「；」分隔，各取「/」后的最后一段。 */
export function leafDepartments(path: string | null | undefined): string {
  if (!path) return "";
  return path
    .split("；")
    .map((one) => one.slice(one.lastIndexOf("/") + 1))
    .join("；");
}

type GroupTotals = { employeeId?: string };
type DayRow = { employeeId?: string };

/**
 * 按人分组时把每人的合计行插在这个人的天前面。后端按人分页，一个人的天都在本页，
 * 合计行的顺序就是人的顺序；合计行带 `group`，没有日期，不能勾选也不能核对。
 */
export function withGroupRows<TDay extends DayRow, TGroup extends GroupTotals>(
  days: TDay[],
  groups: TGroup[] | null | undefined,
  head: (group: TGroup, first: TDay | undefined) => TDay,
): TDay[] {
  if (!groups) return days;
  const byEmployee = new Map<string | undefined, TDay[]>();
  for (const day of days) {
    const list = byEmployee.get(day.employeeId);
    if (list) list.push(day);
    else byEmployee.set(day.employeeId, [day]);
  }
  return groups.flatMap((group) => {
    const own = byEmployee.get(group.employeeId) ?? [];
    return [head(group, own[0]), ...own];
  });
}

/** 系统减申请；没有申请的天不比。 */
export function overtimeDiff(hasRequest: boolean | undefined, requested: number | null | undefined, system: number | null | undefined): number | undefined {
  if (!hasRequest || requested == null) return undefined;
  return (system ?? 0) - requested;
}

/** 状态筛选：页头标签与筛选面板共用一个键 `State`，留空为全部。 */
export const REVIEW_STATES = ["pending", "differs", "unrequested", "clerk", "agreed"] as const;
export type ReviewState = (typeof REVIEW_STATES)[number];

/**
 * 状态筛选对应的接口参数。待核对 = 没核对的天加上与文员表不符的天（后端 Pending）；
 * 不一致、无申请只看没核对的；一致是不用核对的天（申请或文员表与打卡一致、没人定过）。
 */
export function stateParams(state: string): {
  Pending?: boolean;
  Confirmed?: boolean;
  Comparison?: 0 | 1 | 2;
  ClerkMismatch?: boolean;
  Agreed?: boolean;
} {
  switch (state) {
    case "pending":
      return { Pending: true };
    case "differs":
      return { Confirmed: false, Comparison: OVERTIME_COMPARISON.Differs };
    case "unrequested":
      return { Confirmed: false, Comparison: OVERTIME_COMPARISON.Unrequested };
    case "clerk":
      return { ClerkMismatch: true };
    case "agreed":
      return { Agreed: true };
    default:
      return {};
  }
}

/** 计薪方式范围：`frontline` 是一线三类（默认），数字是单个计薪方式，留空为全部。 */
export function scopeParams(scope: string): { Frontline?: boolean; PayType?: 0 | 1 | 2 | 3 } {
  if (scope === "frontline") return { Frontline: true };
  if (/^[0-3]$/.test(scope)) return { PayType: Number(scope) as 0 | 1 | 2 | 3 };
  return {};
}
