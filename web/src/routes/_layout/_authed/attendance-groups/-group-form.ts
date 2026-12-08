import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import {
  postApiAttendanceAttendanceGroupsBody,
  postApiAttendanceAttendanceGroupsBodyCodeMax,
  postApiAttendanceAttendanceGroupsBodyHolidayCalendarCodeMax,
  postApiAttendanceAttendanceGroupsBodyNameMax,
} from "@/api/schemas/attendance-group/attendance-group";
import {
  EMPTY_VERSION_VALUES,
  type PolicyVersionFormValues,
  policyVersionShape,
  versionSaveIssue,
} from "@/components/attendance/policy-version";
import {
  DAY_MS,
  dayNumber,
  dayOfWeek,
  isMonday,
  mondayOf,
  toDayTimeInput,
  toIsoDate as toIso,
  toUtcMs as toUtc,
} from "@/components/attendance/time";

/** WorkPatternType 后端整型值，assignments/-assignment-form.ts 判断覆盖基准日是否显示时
 *  复用的同一套编号，不要在那边另开一份数字常量。 */
export const WORK_PATTERN_TYPE = { Weekly: 0, AlternatingWeekly: 1, Cycle: 2, Rotation: 3 } as const;

export const WORK_PATTERN_TYPE_KEYS: Record<number, string> = {
  [WORK_PATTERN_TYPE.Weekly]: "App::WorkPatternType:Weekly",
  [WORK_PATTERN_TYPE.AlternatingWeekly]: "App::WorkPatternType:AlternatingWeekly",
  [WORK_PATTERN_TYPE.Cycle]: "App::WorkPatternType:Cycle",
  [WORK_PATTERN_TYPE.Rotation]: "App::WorkPatternType:Rotation",
};

/** 与后端 AttendanceConsts.MaxRotationWeeks 相同的技术上限，只为就地拦住误填。 */
export const MAX_ROTATION_WEEKS = 26;

/** 加班规则固定三条，下标即 DayKindCategory：Workday 0、RestDay 1、PublicHoliday 2。 */
export const OVERTIME_CATEGORY_KEYS: Record<number, string> = {
  0: "App::OvertimeCategory:Workday",
  1: "App::OvertimeCategory:RestDay",
  2: "App::OvertimeCategory:PublicHoliday",
};

export const OVERTIME_COMPENSATION_KEYS: Record<number, string> = {
  0: "App::OvertimeCompensation:Pay",
  1: "App::OvertimeCompensation:CompTime",
  2: "App::OvertimeCompensation:NotCounted",
};

export interface WorkPatternValue {
  type: string;
  shiftId: string;
  /** .NET DayOfWeek 值：周日 0…周六 6，与后端同一套编号，两侧不做重排。 */
  restDays: number[];
  altRestDays: number[];
  /** Cycle 是逐日序列（可含空表示休息）；Rotation 是轮换顺序的班次列表（不能有空）。 */
  sequence: string[];
  anchorDate: string;
  /** 只在 Rotation 有意义：每几周换到序列的下一个班次；NaN 表示未填。 */
  rotationWeeks: number;
}

/** compensation 空串、数值 NaN 表示该格未填。 */
export interface OvertimeRuleValue {
  category: string;
  compensation: string;
  multiplier: number;
  /** 精确到的选择，值是对应的取整步长分钟数：空串未选，"0" 不取整，"60" 精确到 1 小时，"30" 精确到半小时，"6" 精确到 0.1 小时；其余数字是库里读回的旧值。 */
  roundingMinutes: string;
  /** 空串表示未选；选了 1 小时、半小时或 0.1 小时时必须选，不取整时不提交。 */
  roundingMode: string;
  dailyCapMinutes: number;
  /** 起步分钟，NaN 表示不设起步。 */
  minimumMinutes: number;
  /** 取整容忍分钟：向下取整时离下一档差这么多分钟以内算满；NaN 表示不容忍。 */
  roundingToleranceMinutes: number;
}

/** 一个候选班次与它的匹配时段；时段拆成「时刻 + 次日」，空时刻表示未填。 */
export interface ShiftMatchCandidateValue {
  shiftId: string;
  start: string;
  startNextDay: boolean;
  end: string;
  endNextDay: boolean;
}

/** 关掉开关即不按打卡匹配；候选行在关掉时保留在表单里，只是不提交。 */
export interface ShiftMatchValue {
  enabled: boolean;
  candidates: ShiftMatchCandidateValue[];
}

export interface AttendanceGroupFormValues extends PolicyVersionFormValues {
  code: string;
  name: string;
  workPattern: WorkPatternValue;
  holidayCalendarCode: string;
  monthlyOvertimeCapMinutes: number;
  makeupDeadlineHours: number;
  generateIssues: boolean;
  lateAbsenceGraceMinutes: number;
  lateAbsenceStepMinutes: number;
  earlyLeaveAbsenceGraceMinutes: number;
  earlyLeaveAbsenceStepMinutes: number;
  /** 开启后才统计加班工时；关闭时加班规则不参与核算。 */
  overtimeEnabled: boolean;
  overtimeRules: OvertimeRuleValue[];
  /** SettlementMode 字符串值域，与其它枚举字段一致。 */
  settlementMode: string;
  shiftMatch: ShiftMatchValue;
}

/** 按 workPattern.type 决定要显示哪些排班输入：Weekly 选班次与休息日；AlternatingWeekly 再加
 *  另一种周的休息日与基准周一；Cycle 排一个可增删的班次序列并加周期基准日。 */
export function workPatternVisibility(type: string): {
  shift: boolean;
  restDays: boolean;
  altRestDays: boolean;
  sequence: boolean;
  anchor: boolean;
  rotationWeeks: boolean;
} {
  if (type === "1")
    return {
      shift: true,
      restDays: true,
      altRestDays: true,
      sequence: false,
      anchor: true,
      rotationWeeks: false,
    };
  if (type === "2")
    return {
      shift: false,
      restDays: false,
      altRestDays: false,
      sequence: true,
      anchor: true,
      rotationWeeks: false,
    };
  if (type === "3")
    return {
      shift: false,
      restDays: true,
      altRestDays: false,
      sequence: true,
      anchor: true,
      rotationWeeks: true,
    };
  return {
    shift: true,
    restDays: true,
    altRestDays: false,
    sequence: false,
    anchor: false,
    rotationWeeks: false,
  };
}

/** 表单里的休息日按周一到周日排列，贴合 HR 习惯；dow 仍是 .NET DayOfWeek 值。 */
export const WEEKDAYS_UI: readonly { dow: number; key: string }[] = [1, 2, 3, 4, 5, 6, 0].map(
  (dow) => ({ dow, key: `App::Weekday:${["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"][dow]}` }),
);

export { isMonday, mondayOf } from "@/components/attendance/time";

/** 交替周不叫「大周/小周」，一律按休息日命名，HR 才不会两边对不上。 */
export function restDaysLabel(L: Localize, restDays: readonly number[]): string {
  if (restDays.length === 0) return L("App::NoRestDay");
  const names = WEEKDAYS_UI.filter((d) => restDays.includes(d.dow)).map((d) => L(d.key));
  return L("App::RestOn", names.join(L("App::ListSeparator")));
}

/** 与后端 WorkPattern.ShiftIdOn 同一算法：周差取奇偶、序列按天取模，负偏移也安全。 */
function shiftOn(p: WorkPatternValue, iso: string): string | null {
  const dow = dayOfWeek(iso);
  if (p.type === "2") {
    const n = p.sequence.length;
    if (n === 0 || !p.anchorDate) return null;
    const idx = (((dayNumber(iso) - dayNumber(p.anchorDate)) % n) + n) % n;
    return p.sequence[idx] || null;
  }
  if (p.type === "3") {
    const n = p.sequence.length;
    if (n === 0 || !p.anchorDate || !Number.isInteger(p.rotationWeeks) || p.rotationWeeks < 1) return null;
    if (p.restDays.includes(dow)) return null;
    // 与后端同一算法：按周差除以 N 向下取整定块，负数取模归一，锚点之前倒推
    const weeks = Math.floor((dayNumber(mondayOf(iso)) - dayNumber(mondayOf(p.anchorDate))) / 7);
    const block = Math.floor(weeks / p.rotationWeeks);
    const idx = ((block % n) + n) % n;
    return p.sequence[idx] || null;
  }
  let rest = p.restDays;
  if (p.type === "1") {
    if (!p.anchorDate) return null;
    const weeks = Math.floor((dayNumber(mondayOf(iso)) - dayNumber(p.anchorDate)) / 7);
    rest = ((weeks % 2) + 2) % 2 === 0 ? p.restDays : p.altRestDays;
  }
  return rest.includes(dow) ? null : p.shiftId || null;
}

/** 逐周展开规则的产出，days[0] 是周一，值为班次 id 或 null（休息）。 */
export function previewWeeks(
  p: WorkPatternValue,
  fromMonday: string,
  weeks = 6,
): { weekStart: string; days: (string | null)[] }[] {
  return Array.from({ length: weeks }, (_, w) => {
    const start = toUtc(fromMonday) + w * 7 * DAY_MS;
    return {
      weekStart: toIso(start),
      days: Array.from({ length: 7 }, (_, i) => shiftOn(p, toIso(start + i * DAY_MS))),
    };
  });
}

export const DEFAULT_PREVIEW_WEEKS = 6;

/** 轮换周期可能超过默认预览窗口，至少要看到一次换班才能核对规则。 */
export function previewWindowWeeks(pattern: WorkPatternValue): number {
  if (
    pattern.type === "3" &&
    Number.isInteger(pattern.rotationWeeks) &&
    pattern.rotationWeeks > 0
  ) {
    return Math.max(DEFAULT_PREVIEW_WEEKS, 2 * pattern.rotationWeeks);
  }
  return DEFAULT_PREVIEW_WEEKS;
}

/** 表单空值：留空即代表这些可空字段“未设置”，与生成侧的 nullish() 语义对齐。 */
export const EMPTY_VALUES: AttendanceGroupFormValues = {
  code: "",
  name: "",
  workPattern: {
    type: "0",
    shiftId: "",
    restDays: [0],
    altRestDays: [],
    sequence: [],
    anchorDate: "",
    rotationWeeks: Number.NaN,
  },
  holidayCalendarCode: "",
  monthlyOvertimeCapMinutes: Number.NaN,
  makeupDeadlineHours: Number.NaN,
  generateIssues: true,
  lateAbsenceGraceMinutes: Number.NaN,
  lateAbsenceStepMinutes: Number.NaN,
  earlyLeaveAbsenceGraceMinutes: Number.NaN,
  earlyLeaveAbsenceStepMinutes: Number.NaN,
  overtimeEnabled: false,
  overtimeRules: emptyOvertimeRules(),
  settlementMode: "0",
  shiftMatch: { enabled: false, candidates: [] },
  ...EMPTY_VERSION_VALUES,
};

/** 只有周排班与大小周有「模式班次」可换，后端也只在这两种模式下接受按打卡匹配。 */
export function shiftMatchAllowed(patternType: string): boolean {
  return patternType === "0" || patternType === "1";
}

export function emptyShiftMatchCandidate(): ShiftMatchCandidateValue {
  return { shiftId: "", start: "", startNextDay: false, end: "", endNextDay: false };
}

const MINUTES_PER_DAY = 1440;

function clockMinutes(time: string, nextDay: boolean): number | null {
  const match = /^(\d{1,2}):(\d{2})/.exec(time);
  if (!match) return null;
  return (nextDay ? MINUTES_PER_DAY : 0) + Number(match[1]) * 60 + Number(match[2]);
}

/** 后端 TimeSpan（"HH:mm:ss" 或跨零点的 "d.HH:mm:ss"）折成分钟数；空值或格式不对返回 null。 */
export function timeSpanMinutes(value: string | null | undefined): number | null {
  const { time, nextDay } = toDayTimeInput(value);
  return clockMinutes(time, nextDay);
}

/** 填齐了的时段折成距当天 0 点的分钟数（可超过 24 小时）；没填齐返回 null。 */
export function candidateWindow(
  candidate: ShiftMatchCandidateValue,
): { start: number; end: number } | null {
  const start = clockMinutes(candidate.start, candidate.startNextDay);
  const end = clockMinutes(candidate.end, candidate.endNextDay);
  return start === null || end === null ? null : { start, end };
}

/** 「04:00」「次日 04:00」：分钟数超过一天的写成次日。 */
export function formatClock(minutes: number, nextDayLabel: string): string {
  const inDay = minutes % MINUTES_PER_DAY;
  const clock = `${String(Math.floor(inDay / 60)).padStart(2, "0")}:${String(inDay % 60).padStart(2, "0")}`;
  return minutes >= MINUTES_PER_DAY ? `${nextDayLabel} ${clock}` : clock;
}

/**
 * 一天 24 小时里没有被任何时段覆盖的空档，按起点排好。从最早的起点数满 24 小时，
 * 绕回来的那截挪回当天显示：05:00 起、次日 04:00 止的配置，空档是 04:00–05:00，不是次日 04:00–05:00。
 * 有没填齐或起止颠倒的行时不算，那是校验要拦的事。
 */
export function uncoveredRanges(
  candidates: readonly ShiftMatchCandidateValue[],
): { start: number; end: number }[] {
  const windows = candidates.map(candidateWindow);
  if (windows.length === 0 || windows.some((w) => w === null || w.start >= w.end)) return [];
  const sorted = [...(windows as { start: number; end: number }[])].sort((a, b) => a.start - b.start);
  const origin = sorted[0].start;
  const gaps: { start: number; end: number }[] = [];
  let cursor = origin;
  for (const window of sorted) {
    if (window.start > cursor) gaps.push({ start: cursor, end: window.start });
    cursor = Math.max(cursor, window.end);
  }
  if (cursor < origin + MINUTES_PER_DAY) gaps.push({ start: cursor, end: origin + MINUTES_PER_DAY });
  return gaps
    .map((gap) =>
      gap.start >= MINUTES_PER_DAY
        ? { start: gap.start - MINUTES_PER_DAY, end: gap.end - MINUTES_PER_DAY }
        : gap,
    )
    .sort((a, b) => a.start - b.start);
}

/** 匹配只关心班次的打卡段；段的起点按后端 TimeSpan 存，跨零点的超过 24 小时。 */
export interface MatchShiftInfo {
  id: string;
  name: string;
  segmentStarts: number[];
}

/**
 * 多段班后面几段的上班时刻落进了别的候选班次的时段：前一段漏打上班卡时，
 * 这一段的上班卡会成为当天第一张，把人匹配成那个班次（如白班午休后的卡被匹配成晚班）。
 * 只提示不拦，边界放哪儿由 HR 定。
 */
export function misroutedSegmentStarts(
  candidates: readonly ShiftMatchCandidateValue[],
  shifts: ReadonlyMap<string, MatchShiftInfo>,
): { shiftId: string; segmentStart: number; otherShiftId: string }[] {
  const result: { shiftId: string; segmentStart: number; otherShiftId: string }[] = [];
  for (const candidate of candidates) {
    const own = candidateWindow(candidate);
    const shift = shifts.get(candidate.shiftId);
    if (!own || !shift) continue;
    for (const segmentStart of shift.segmentStarts.slice(1)) {
      if (segmentStart >= own.start && segmentStart < own.end) continue;
      const other = candidates.find((item) => {
        if (item === candidate || !item.shiftId) return false;
        const window = candidateWindow(item);
        return window !== null && segmentStart >= window.start && segmentStart < window.end;
      });
      if (other) result.push({ shiftId: candidate.shiftId, segmentStart, otherShiftId: other.shiftId });
    }
  }
  return result;
}

/**
 * 与后端 ShiftMatch 同一套约束，提交前就地指出是哪一行：至少两个候选、班次不重复、
 * 起点早于终点、时段不重叠、最早起点到最晚终点不超过 24 小时、模式班次必须在候选里。
 * 自由打卡班不出现在候选下拉里，这里不再判。返回 [行号或 null（整块）, 词条键]。
 */
export function shiftMatchIssues(
  value: ShiftMatchValue,
  patternShiftId: string,
): { index: number | null; field: "shiftId" | "end" | null; key: string }[] {
  const issues: { index: number | null; field: "shiftId" | "end" | null; key: string }[] = [];
  const { candidates } = value;
  if (candidates.length < 2) issues.push({ index: null, field: null, key: "App::ShiftMatchTooFew" });
  const seen = new Set<string>();
  candidates.forEach((candidate, index) => {
    if (!candidate.shiftId) issues.push({ index, field: "shiftId", key: "Form:Required" });
    else if (seen.has(candidate.shiftId))
      issues.push({ index, field: "shiftId", key: "App::ShiftMatchShiftDuplicate" });
    seen.add(candidate.shiftId);
    const window = candidateWindow(candidate);
    if (!window) issues.push({ index, field: "end", key: "App::ShiftMatchWindowRequired" });
    else if (window.start >= window.end)
      issues.push({ index, field: "end", key: "App::ShiftMatchWindowInvalid" });
  });
  const windows = candidates
    .map((candidate, index) => ({ index, window: candidateWindow(candidate) }))
    .filter((item): item is { index: number; window: { start: number; end: number } } =>
      item.window !== null && item.window.start < item.window.end,
    )
    .sort((a, b) => a.window.start - b.window.start);
  for (let i = 1; i < windows.length; i++) {
    if (windows[i].window.start < windows[i - 1].window.end)
      issues.push({ index: windows[i].index, field: "end", key: "App::ShiftMatchOverlap" });
  }
  if (windows.length > 0) {
    const span =
      Math.max(...windows.map((item) => item.window.end)) - windows[0].window.start;
    if (span > MINUTES_PER_DAY) issues.push({ index: null, field: null, key: "App::ShiftMatchSpanTooLong" });
  }
  if (patternShiftId && !candidates.some((candidate) => candidate.shiftId === patternShiftId))
    issues.push({ index: null, field: null, key: "App::ShiftMatchPatternShiftMissing" });
  return issues;
}

/** 加班取整的四种选择：值是后端的取整步长分钟数。 */
export const OVERTIME_ROUNDING_CHOICES = [
  { value: "0", key: "App::OvertimeRoundingNone" },
  { value: "60", key: "App::OvertimeRoundingHour" },
  { value: "30", key: "App::OvertimeRoundingHalfHour" },
  { value: "6", key: "App::OvertimeRoundingTenth" },
] as const;

/** 读回的步长不在四种选择里（旧数据）：需要 HR 重新选。 */
export const isOvertimeRoundingLegacy = (value: string) =>
  value !== "" && !OVERTIME_ROUNDING_CHOICES.some((choice) => choice.value === value);

export const overtimeRoundingFromMinutes = (minutes: number | null | undefined): string =>
  minutes == null || Number.isNaN(minutes) ? "" : String(minutes);

/** 取整步长分钟数；0 表示不取整。调用前表单已通过校验，不会是空串。 */
export const overtimeRoundingToMinutes = (value: string): number => Number(value);

/**
 * 三个日别各一行、全部留空：倍率、取整、补偿方式都是公司加班制度，没有配置就等于没有这条规则，
 * 不替业务方预填。类别与顺序固定，不可增删。
 */
export function emptyOvertimeRules(): OvertimeRuleValue[] {
  return ["0", "1", "2"].map((category) => ({
    category,
    compensation: "",
    multiplier: Number.NaN,
    roundingMinutes: "",
    roundingMode: "",
    dailyCapMinutes: Number.NaN,
    minimumMinutes: Number.NaN,
    roundingToleranceMinutes: Number.NaN,
  }));
}

const isOvertimeRuleBlank = (rule: OvertimeRuleValue) =>
  rule.compensation === "" &&
  Number.isNaN(rule.multiplier) &&
  rule.roundingMinutes === "" &&
  rule.roundingMode === "" &&
  Number.isNaN(rule.dailyCapMinutes) &&
  Number.isNaN(rule.minimumMinutes) &&
  Number.isNaN(rule.roundingToleranceMinutes);

/** 取整容忍只配合向下取整（RoundingMode.Down = "2"），且大于 0、小于取整步长；留空总是合法。 */
export function overtimeToleranceValid(rule: OvertimeRuleValue): boolean {
  const tolerance = rule.roundingToleranceMinutes;
  if (Number.isNaN(tolerance)) return true;
  const step = Number(rule.roundingMinutes);
  return rule.roundingMode === "2" && step > 0 && tolerance > 0 && tolerance < step;
}

/** 后端只收空列表或完整三条：三行全空即未配置加班规则，提交空列表。 */
export function overtimeRulesConfigured(rules: readonly OvertimeRuleValue[]): boolean {
  return !rules.every(isOvertimeRuleBlank);
}

/**
 * 可空数值字段的值域：`NumberField` 把空输入映射成 NaN 表示“未填”（见 form-hook.tsx），
 * 但 `z.number()` 默认拒绝 NaN。真正可空的字段要放行 NaN 才能提交，故用 NaN 联合覆盖
 * 默认行为。补卡时限、加班上限、判罚阶梯都是可空的：留空即没有这条限制，由业务方按公司制度配。
 */
const optionalNumberValue = () => z.union([z.number(), z.nan()]);

const workPatternValueSchema = z.object({
  type: z.string(),
  shiftId: z.string(),
  restDays: z.array(z.number()),
  altRestDays: z.array(z.number()),
  sequence: z.array(z.string()),
  anchorDate: z.string(),
  rotationWeeks: optionalNumberValue(),
});

const shiftMatchValueSchema = z.object({
  enabled: z.boolean(),
  candidates: z.array(
    z.object({
      shiftId: z.string(),
      start: z.string(),
      startNextDay: z.boolean(),
      end: z.string(),
      endNextDay: z.boolean(),
    }),
  ),
});

const overtimeRuleValueSchema = z.object({
  category: z.string(),
  compensation: z.string(),
  multiplier: optionalNumberValue(),
  roundingMinutes: z.string(),
  roundingMode: z.string(),
  dailyCapMinutes: optionalNumberValue(),
  minimumMinutes: optionalNumberValue(),
  roundingToleranceMinutes: optionalNumberValue(),
});

/**
 * 以生成的 body schema 为基底：workPattern 整体重声明成表单的字符串值域形状；
 * 可空字符串字段在表单里恒有值（空串表示未指定），故收紧成必填以匹配表单值类型；
 * 可空数值字段改用 `optionalNumberValue()` 放行 NaN，而不是收紧成 `z.number()`——
 * 后者会拒绝 NumberField 的空值哨兵，导致这些字段留空时整张表单无法提交；
 * overtimeRules 固定三条，category/compensation 同其余枚举字段一律用字符串值域；
 * 三行要么全空、要么补偿方式倍率取整都填，与后端「空列表或完整三条」一致；开启加班统计时三行必须配齐。
 */
export function createAttendanceGroupSchema(L: Localize) {
  return postApiAttendanceAttendanceGroupsBody
    .omit({
      workPattern: true,
      holidayCalendarCode: true,
      monthlyOvertimeCapMinutes: true,
      makeupDeadlineHours: true,
      generateIssues: true,
      lateAbsenceGraceMinutes: true,
      lateAbsenceStepMinutes: true,
      earlyLeaveAbsenceGraceMinutes: true,
      earlyLeaveAbsenceStepMinutes: true,
      overtimeEnabled: true,
      overtimeRules: true,
      settlementMode: true,
      shiftMatch: true,
    })
    .extend({
      code: z
        .string()
        .trim()
        .min(1, L("App::GroupCodeRequired"))
        .max(postApiAttendanceAttendanceGroupsBodyCodeMax),
      name: z
        .string()
        .trim()
        .min(1, L("App::GroupNameRequired"))
        .max(postApiAttendanceAttendanceGroupsBodyNameMax),
      workPattern: workPatternValueSchema,
      holidayCalendarCode: z
        .string()
        .max(postApiAttendanceAttendanceGroupsBodyHolidayCalendarCodeMax),
      monthlyOvertimeCapMinutes: optionalNumberValue(),
      makeupDeadlineHours: optionalNumberValue(),
      generateIssues: z.boolean(),
      lateAbsenceGraceMinutes: optionalNumberValue(),
      lateAbsenceStepMinutes: optionalNumberValue(),
      earlyLeaveAbsenceGraceMinutes: optionalNumberValue(),
      earlyLeaveAbsenceStepMinutes: optionalNumberValue(),
      overtimeEnabled: z.boolean(),
      overtimeRules: z.array(overtimeRuleValueSchema),
      settlementMode: z.string(),
      shiftMatch: shiftMatchValueSchema,
      ...policyVersionShape,
    })
    .superRefine((value, ctx) => {
      const versionIssue = versionSaveIssue(value);
      if (versionIssue)
        ctx.addIssue({
          code: "custom",
          path: ["newVersionFrom"],
          message: L(versionIssue === "required" ? "App::VersionDateRequired" : "App::VersionDateTaken"),
        });
      if (value.overtimeEnabled || overtimeRulesConfigured(value.overtimeRules)) {
        value.overtimeRules.forEach((rule, index) => {
          const missing = [
            rule.compensation === "" && "compensation",
            Number.isNaN(rule.multiplier) && "multiplier",
            rule.roundingMinutes === "" && "roundingMinutes",
            ["60", "30", "6"].includes(rule.roundingMinutes) &&
              rule.roundingMode === "" &&
              "roundingMode",
          ].filter((field): field is string => !!field);
          for (const field of missing) {
            ctx.addIssue({
              code: "custom",
              path: ["overtimeRules", index, field],
              message: L("App::OvertimeRulesIncomplete"),
            });
          }
        });
      }
      value.overtimeRules.forEach((rule, index) => {
        if (!overtimeToleranceValid(rule))
          ctx.addIssue({
            code: "custom",
            path: ["overtimeRules", index, "roundingToleranceMinutes"],
            message: L("App::OvertimeRoundingToleranceInvalid"),
          });
        if (isOvertimeRoundingLegacy(rule.roundingMinutes))
          ctx.addIssue({
            code: "custom",
            path: ["overtimeRules", index, "roundingMinutes"],
            message: L("App::OvertimeRoundingPick"),
          });
      });
      const pattern = value.workPattern;
      if (value.shiftMatch.enabled && shiftMatchAllowed(pattern.type)) {
        for (const issue of shiftMatchIssues(value.shiftMatch, pattern.shiftId)) {
          ctx.addIssue({
            code: "custom",
            path:
              issue.index === null
                ? ["shiftMatch", "candidates"]
                : ["shiftMatch", "candidates", issue.index, issue.field ?? "end"],
            message: L(issue.key),
          });
        }
      }
      if ((pattern.type === "0" || pattern.type === "1") && !pattern.shiftId) {
        ctx.addIssue({
          code: "custom",
          path: ["workPattern", "shiftId"],
          message: L("App::ShiftRequired"),
        });
      }
      // 交替从基准周起算，基准日不是周一整套排班会整体错位一天。
      if (pattern.type === "1" && pattern.anchorDate && !isMonday(pattern.anchorDate)) {
        ctx.addIssue({
          code: "custom",
          path: ["workPattern", "anchorDate"],
          message: L("App::AnchorMustBeMonday", mondayOf(pattern.anchorDate)),
        });
      }
      if (pattern.type === "3") {
        const shifts = pattern.sequence;
        if (shifts.length < 2 || shifts.some((id) => !id) || new Set(shifts).size !== shifts.length) {
          ctx.addIssue({
            code: "custom",
            path: ["workPattern", "sequence"],
            message: L("App::RotationShiftsInvalid"),
          });
        }
        if (
          !Number.isInteger(pattern.rotationWeeks) ||
          pattern.rotationWeeks < 1 ||
          pattern.rotationWeeks > MAX_ROTATION_WEEKS
        ) {
          ctx.addIssue({
            code: "custom",
            path: ["workPattern", "rotationWeeks"],
            message: L("App::RotationWeeksInvalid", MAX_ROTATION_WEEKS),
          });
        }
        // 轮换按周切块，锚点不是周一整块会错位；空锚点后端也不收
        if (!pattern.anchorDate) {
          ctx.addIssue({
            code: "custom",
            path: ["workPattern", "anchorDate"],
            message: L("Form:Required"),
          });
        } else if (!isMonday(pattern.anchorDate)) {
          ctx.addIssue({
            code: "custom",
            path: ["workPattern", "anchorDate"],
            message: L("App::AnchorMustBeMonday", mondayOf(pattern.anchorDate)),
          });
        }
      }
    });
}
