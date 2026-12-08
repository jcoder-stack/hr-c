import type { GetApiAttendanceSchedulesRosterParams, JcStackAttendanceScheduleRosterDto } from "@/api/models";
import { addDays, mondayOf } from "@/components/attendance/time";

/** 后端 ScheduleDecidedBy 的取值，顺序即优先级：员工覆盖压过考勤组覆盖，再压过节假日日历与规则。 */
export const DECIDED_BY = {
  EmployeeOverride: 0,
  GroupOverride: 1,
  HolidayCalendar: 2,
  Pattern: 3,
  MatchedByPunch: 4,
  MatchedByRequest: 5,
  MatchPending: 6,
} as const;

/** 后端 DayKind 的取值。 */
export const DAY_KIND = {
  ScheduledWorkday: 0,
  RestDay: 1,
  PublicHoliday: 2,
  CompanyHoliday: 3,
  CompensatoryRest: 4,
  PaidRestDay: 5,
} as const;

/** 后端 ScheduleOverrideKind：工作日、休息，以及不上班但算出勤的调休。 */
export const OVERRIDE_KIND = { ScheduledWorkday: 0, RestDay: 1, PaidRestDay: 2 } as const;

/** 后端 ScheduleOverrideScope：本页只按员工改班，不下发考勤组范围的覆盖。 */
export const OVERRIDE_SCOPE_EMPLOYEE = 0;

export const DAY_KIND_KEYS: Record<number, string> = {
  0: "App::DayKind:ScheduledWorkday",
  1: "App::DayKind:RestDay",
  2: "App::DayKind:PublicHoliday",
  3: "App::DayKind:CompanyHoliday",
  4: "App::DayKind:CompensatoryRest",
  5: "App::DayKind:PaidRestDay",
};

/** 一格排班：`kind` 为 null 表示这一天还没生成；`overrideId` 为 null 表示没有可清除的员工覆盖。 */
export interface RosterCell {
  kind: number | null;
  shiftId: string | null;
  decidedBy: number | null;
  overrideId: string | null;
  /** 这条覆盖是「以文员为准」一并排上班时生成的。 */
  fromClerk?: boolean;
  /** 改班时填的原因，抽屉与弹层里跟在「人改过」后面。 */
  reason?: string;
  /** 这天不在职（入职前、离职后）：本就没有排班，不算「还没生成」，也不能改。 */
  inactive?: boolean;
}

export type RosterIndex = Map<string, Map<string, RosterCell>>;

const dateKey = (value: string) => value.slice(0, 10);

/**
 * 把 roster 的 days 与 overrides join 成「员工 × 日期」的二维索引，网格按坐标取格。
 *
 * 只给已生成的格挂 overrideId：后端在写覆盖后立即重算受影响的日排班，覆盖必然有对应的天；
 * 考勤组范围的覆盖不落到员工格上，否则会给出一个删了也回不到规则的清除入口。
 */
export function indexRoster(dto: JcStackAttendanceScheduleRosterDto): RosterIndex {
  const index: RosterIndex = new Map();
  for (const day of dto.days ?? []) {
    if (!day.employeeId || !day.date) continue;
    let row = index.get(day.employeeId);
    if (!row) {
      row = new Map();
      index.set(day.employeeId, row);
    }
    row.set(dateKey(day.date), {
      kind: day.kind ?? null,
      shiftId: day.shiftId ?? null,
      decidedBy: day.decidedBy ?? null,
      overrideId: null,
    });
  }
  for (const employee of dto.employees ?? []) {
    if (!employee.id) continue;
    let row = index.get(employee.id);
    for (const date of employee.inactiveDates ?? []) {
      if (!row) {
        row = new Map();
        index.set(employee.id, row);
      }
      const key = dateKey(date);
      if (!row.has(key)) row.set(key, { kind: null, shiftId: null, decidedBy: null, overrideId: null, inactive: true });
    }
  }
  for (const override of dto.overrides ?? []) {
    if (override.scope !== OVERRIDE_SCOPE_EMPLOYEE) continue;
    if (!override.targetId || !override.date || !override.id) continue;
    const cell = index.get(override.targetId)?.get(dateKey(override.date));
    if (cell) {
      cell.overrideId = override.id;
      if (override.correctionId) cell.fromClerk = true;
      if (override.reason) cell.reason = override.reason;
    }
  }
  return index;
}

export function dateRange(fromIso: string, days: number): string[] {
  return Array.from({ length: days }, (_, i) => addDays(fromIso, i));
}

/** 网格固定以周为单位对齐，从本周一起两周，HR 看排班时习惯以周为节奏。 */
export function twoWeekWindow(todayIso: string): { from: string; to: string } {
  const from = mondayOf(todayIso);
  return { from, to: addDays(from, 13) };
}

export function cellSource(cell: RosterCell): "override" | "calendar" | "pattern" | "none" {
  switch (cell.decidedBy) {
    case DECIDED_BY.EmployeeOverride:
    case DECIDED_BY.GroupOverride:
      return "override";
    case DECIDED_BY.HolidayCalendar:
      return "calendar";
    // 按打卡匹配是在规则说上班之后再换班次，来源仍算规则给的
    case DECIDED_BY.Pattern:
    case DECIDED_BY.MatchedByPunch:
    case DECIDED_BY.MatchedByRequest:
    case DECIDED_BY.MatchPending:
      return "pattern";
    default:
      return "none";
  }
}

export const CELL_SOURCE_KEYS: Record<string, string> = {
  override: "App::Roster:Source:Override",
  calendar: "App::Roster:Source:Calendar",
  pattern: "App::Roster:Source:Pattern",
  none: "App::Roster:NotGenerated",
};

/** 来源词条：由「以文员为准」排上的覆盖单独标出，其余按来源。 */
export function cellSourceKey(cell: RosterCell): string {
  if (cell.overrideId !== null && cell.fromClerk) return "App::Roster:Source:Clerk";
  return CELL_SOURCE_KEYS[cellSource(cell)];
}

/** 网格摘要里可以点来筛人的三类格子。 */
export type RosterFilter = "override" | "pending" | "notGenerated";

/**
 * 一格算不算某类：人改过看有没有员工覆盖或考勤组覆盖；班次待定只算今天及以后还没上班卡的天
 * （过去没卡的天已按默认班次判，不再待定）；未生成是这天还没有日排班。
 */
export function cellIs(cell: RosterCell, date: string, today: string, filter: RosterFilter): boolean {
  if (filter === "override") return cellSource(cell) === "override";
  if (filter === "notGenerated") return cell.kind === null && !cell.inactive;
  return (
    cell.kind === DAY_KIND.ScheduledWorkday && cell.decidedBy === DECIDED_BY.MatchPending && date.slice(0, 10) >= today
  );
}

const EMPTY: RosterCell = { kind: null, shiftId: null, decidedBy: null, overrideId: null };

/** 本视图各类格子的数目，网格上方的摘要用。 */
export function rosterStats(
  employeeIds: string[],
  index: RosterIndex,
  dates: string[],
  today: string,
): Record<RosterFilter, number> {
  const stats: Record<RosterFilter, number> = { override: 0, pending: 0, notGenerated: 0 };
  for (const id of employeeIds) {
    const row = index.get(id);
    for (const date of dates) {
      const cell = row?.get(date) ?? EMPTY;
      for (const filter of ["override", "pending", "notGenerated"] as const) {
        if (cellIs(cell, date, today, filter)) stats[filter] += 1;
      }
    }
  }
  return stats;
}

/** 这个人在本视图里有没有这类格子；摘要被点中时网格只留这些人。 */
export function rowHas(
  row: Map<string, RosterCell> | undefined,
  dates: string[],
  today: string,
  filter: RosterFilter,
): boolean {
  return dates.some((date) => cellIs(row?.get(date) ?? EMPTY, date, today, filter));
}

/** 单人抽屉顶部的四个数：上班不含班次待定的天，休息含节假日与调休。 */
export function employeeSummary(
  row: Map<string, RosterCell> | undefined,
  dates: string[],
  today: string,
): { work: number; rest: number; override: number; pending: number } {
  const summary = { work: 0, rest: 0, override: 0, pending: 0 };
  for (const date of dates) {
    const cell = row?.get(date) ?? EMPTY;
    const pending = cellIs(cell, date, today, "pending");
    if (pending) summary.pending += 1;
    else if (cell.kind === DAY_KIND.ScheduledWorkday) summary.work += 1;
    else if (cell.kind !== null) summary.rest += 1;
    if (cellIs(cell, date, today, "override")) summary.override += 1;
  }
  return summary;
}

/** 本视图用到的班次与各排了几天，按天数从多到少（同数按 id）：图例与「改这天」的顺序。 */
export function shiftsInView(
  employeeIds: string[],
  index: RosterIndex,
  dates: string[],
  today: string,
): { shiftId: string; days: number }[] {
  const days = new Map<string, number>();
  for (const id of employeeIds) {
    const row = index.get(id);
    for (const date of dates) {
      const cell = row?.get(date) ?? EMPTY;
      if (cell.kind !== DAY_KIND.ScheduledWorkday || !cell.shiftId) continue;
      if (cellIs(cell, date, today, "pending")) continue;
      days.set(cell.shiftId, (days.get(cell.shiftId) ?? 0) + 1);
    }
  }
  return [...days]
    .sort(([a, x], [b, y]) => y - x || a.localeCompare(b))
    .map(([shiftId, count]) => ({ shiftId, days: count }));
}

/** 部门下拉里的「全部部门」：Radix Select 不收空串，用一个不会撞上 GUID 的占位值。 */
export const ALL_DEPARTMENTS = "all-departments";

/**
 * 排班表的查询条件：部门与找人关键字可以一起收窄；选「全部部门」时必须有关键字，
 * 否则一屏要拉全公司，返回 null 表示先不查。
 */
export function rosterQuery(
  departmentId: string,
  keyword: string,
  from: string,
  to: string,
): GetApiAttendanceSchedulesRosterParams | null {
  const filter = keyword.trim();
  const allDepartments = departmentId === ALL_DEPARTMENTS;
  if (departmentId === "" || (allDepartments && filter === "")) return null;
  return {
    DepartmentId: allDepartments ? undefined : departmentId,
    Filter: filter === "" ? undefined : filter,
    From: from,
    To: to,
  };
}
