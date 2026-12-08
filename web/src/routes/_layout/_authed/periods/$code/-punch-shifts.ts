import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendancePolicyShiftDto as ShiftDto,
} from "@/api/models";
import { toDayTimeInput } from "@/components/attendance/time";
import { isRestKind } from "@/routes/_layout/_authed/periods/-day-calendar";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

export type ShiftLabel = "day" | "night";

export interface UnpairedPunch {
  atLocal: string;
  side: 0 | 1 | null;
}

export interface DayShift {
  label: ShiftLabel | null;
  /** 首张上班卡与末张下班卡的本地时刻 "HH:mm"；endDayOffset 为下班卡比这天晚几天 */
  span: { start: string; end: string; endDayOffset: number } | null;
  unpaired: UnpairedPunch[];
}

export type ScheduleDiff =
  | "nightOnDayShift"
  | "dayOnNightShift"
  | "workedOnRest"
  | "nightTailOnDayShift"
  | "shiftMismatch";

/**
 * 后端按整月实际打卡配好的日 / 夜班（spec D912，规则在 Domain 的 ActualShiftPairing）换成格子用的形状；
 * 没有打卡上下文的天当作「不标」。
 */
export function dayShiftOf(day: DayDto): DayShift {
  const actual = day.actualShift;
  if (!actual) return { label: null, span: null, unpaired: [] };
  const label: ShiftLabel | null = actual.label === 1 ? "night" : actual.label === 0 ? "day" : null;
  return {
    label,
    span:
      actual.startLocal && actual.endLocal
        ? { start: actual.startLocal, end: actual.endLocal, endDayOffset: actual.endDayOffset ?? 0 }
        : null,
    unpaired: (actual.unpaired ?? []).map((punch) => ({
      atLocal: punch.atLocal ?? "",
      side: punch.side === 0 ? 0 : punch.side === 1 ? 1 : null,
    })),
  };
}

/** 当天排的班是否跨零点；没有段（未核算）时不知道，返回 null。 */
export function scheduledCrossesMidnight(day: DayDto): boolean | null {
  const segments = day.segments ?? [];
  if (segments.length === 0 || !day.date) return null;
  const date = day.date;
  return segments.some((segment) => (segment.plannedEndLocal ?? "").slice(0, 10) > date);
}

/** 班次本身跨不跨零点：固定班看有没有一段在次日下班；弹性与自由打卡没有固定下班时刻，不预判。 */
export function shiftCrossesMidnight(shift: Pick<ShiftDto, "type" | "segments">): boolean | null {
  if (shift.type !== 0) return null;
  return (shift.segments ?? []).some((segment) => toDayTimeInput(segment.end).nextDay);
}

/** 选班次的下拉写班次名、不带编码；跨零点的加「夜班」，与格子角标同一口径。 */
export function shiftOptionLabel(shift: Pick<ShiftDto, "type" | "segments" | "name">, nightLabel: string): string {
  return shiftCrossesMidnight(shift) ? `${shift.name} · ${nightLabel}` : (shift.name ?? "");
}

/** 实际日 / 夜与排班哪里不一样，只看三样东西，排班可以是当天的也可以是还没保存的。 */
export function scheduleDiffOf(label: ShiftLabel | null, rest: boolean, crosses: boolean | null): ScheduleDiff | null {
  if (label === null) return null;
  if (rest) return "workedOnRest";
  if (crosses === null) return null;
  if (label === "night" && !crosses) return "nightOnDayShift";
  if (label === "day" && crosses) return "dayOnNightShift";
  return null;
}

/** 这天有没有实际上班的痕迹：配出了日 / 夜标签，或有没配成班的打卡。 */
export function hasWorked(shift: DayShift): boolean {
  return shift.label !== null || shift.unpaired.length > 0;
}

/**
 * 实际上的班与排班哪里不一样；没核算或一样时返回 null。
 * 工作日只认后端判出的「班次与打卡不符」：日 / 夜标签按跨零点贴，按班上班、加班过了零点也会贴「夜」，
 * 单凭标签比会把这种天误画成不同。后端判了不符却说不出日夜对不上（当天无标签，或标签与排班对得上），
 * 分别给「下夜班」与通用文案，不猜。
 */
export function scheduleDiff(day: DayDto, shift: DayShift): ScheduleDiff | null {
  if (isRestKind(day.kind)) return hasWorked(shift) ? "workedOnRest" : null;
  if (((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) === 0) return null;
  if (shift.label === null) return "nightTailOnDayShift";
  return scheduleDiffOf(shift.label, false, scheduledCrossesMidnight(day)) ?? "shiftMismatch";
}
