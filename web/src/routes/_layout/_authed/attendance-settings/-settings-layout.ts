import type { SettingsFormValues } from "@/routes/_layout/_authed/attendance-settings/-settings-form";

export type SettingKey = keyof SettingsFormValues;

/** 改了之后要做什么才在结果里体现；口径来自各项的提示与操作指南。 */
export type SettingEffect = "recalc" | "summarize" | "export";

export type SettingKind =
  | "switch"
  | "number"
  | "nullableNumber"
  | "time"
  | "select"
  | "text"
  | "payTypes";

export interface SettingRowMeta {
  key: SettingKey;
  kind: SettingKind;
  /** 一句话说明的词条键，常驻显示。 */
  brief: string;
  /** 完整说明的词条键，点「说明」才展开。 */
  detail?: string;
  /** 只在与所在分区不同时填。 */
  effect?: SettingEffect;
  /** 是规则（能开能关）而不是基准值：计入导航的「已启用 / 总数」，参与「只看已启用」。 */
  rule?: boolean;
  step?: string;
}

export const LEAVE_COLUMNS = [
  "leaveTypesCountedAsAttendance",
  "leaveTypesCountedAsAttendanceGeneralHourly",
  "leaveTypesCountedAsAttendanceGeneralHourlyWeekday",
  "leaveTypesCountedAsAttendanceHourly",
  "leaveTypesCountedAsAttendancePiece",
] as const satisfies readonly SettingKey[];

export const PENALTY_LADDER = [
  ["hrReportLateEarlyPenaltyThresholdMinutes", "hrReportLateEarlyPenaltyDays"],
  ["hrReportLateEarlyPenaltySecondThresholdMinutes", "hrReportLateEarlyPenaltySecondDays"],
] as const satisfies readonly (readonly [SettingKey, SettingKey])[];

export interface SettingSectionMeta {
  id: string;
  title: string;
  description?: string;
  effect?: SettingEffect;
  /** 分区内的特殊块：假别勾选表放在行之后，折事假阶梯放在行之前。 */
  block?: "leaveMatrix" | "penaltyLadder";
  rows: SettingRowMeta[];
}

export const SETTING_SECTIONS: SettingSectionMeta[] = [
  {
    id: "period",
    title: "App::PeriodSection",
    description: "App::PeriodSectionDesc",
    rows: [
      { key: "periodStartDay", kind: "number", brief: "App::PeriodStartDayBrief", detail: "App::PeriodStartDayHint" },
      { key: "scheduleHorizonMonths", kind: "number", brief: "App::ScheduleHorizonMonthsBrief" },
      {
        key: "scheduleHorizonAutoRoll",
        kind: "switch",
        brief: "App::ScheduleHorizonAutoRollBrief",
        detail: "App::ScheduleHorizonAutoRollHint",
        rule: true,
      },
      {
        key: "scheduleWindowToleranceHours",
        kind: "number",
        brief: "App::ScheduleWindowToleranceHoursBrief",
        effect: "recalc",
      },
      { key: "defaultAttendanceGroupId", kind: "select", brief: "App::DefaultAttendanceGroupBrief", effect: "recalc" },
    ],
  },
  {
    id: "daily",
    title: "App::SettingsSection:Daily",
    description: "App::SettingsSection:DailyDesc",
    effect: "recalc",
    rows: [
      { key: "standardWorkdayMinutes", kind: "number", brief: "App::StandardWorkdayMinutesBrief" },
      { key: "halfDaySplitTime", kind: "time", brief: "App::HalfDaySplitTimeBrief" },
      {
        key: "halfDayByWorkMinutes",
        kind: "switch",
        brief: "App::HalfDayByWorkMinutesBrief",
        detail: "App::HalfDayByWorkMinutesHint",
        rule: true,
      },
      {
        key: "multiSegmentWorkByOuterPunches",
        kind: "switch",
        brief: "App::MultiSegmentWorkByOuterPunchesBrief",
        detail: "App::MultiSegmentWorkByOuterPunchesHint",
        rule: true,
      },
      {
        key: "segmentWorkByOnePunch",
        kind: "switch",
        brief: "App::SegmentWorkByOnePunchBrief",
        detail: "App::SegmentWorkByOnePunchHint",
        rule: true,
      },
      {
        key: "deductRaisedLeaveFromWork",
        kind: "switch",
        brief: "App::DeductRaisedLeaveFromWorkBrief",
        detail: "App::DeductRaisedLeaveFromWorkHint",
        rule: true,
      },
      {
        key: "exemptHireDate",
        kind: "switch",
        brief: "App::ExemptHireDateBrief",
        detail: "App::ExemptHireDateHint",
        rule: true,
      },
      {
        key: "exemptLeaveDate",
        kind: "switch",
        brief: "App::ExemptLeaveDateBrief",
        detail: "App::ExemptLeaveDateHint",
        rule: true,
      },
    ],
  },
  {
    id: "deadline",
    title: "App::SettingsSection:Deadline",
    description: "App::SettingsSection:DeadlineDesc",
    effect: "recalc",
    rows: [
      {
        key: "makeupAcceptanceDays",
        kind: "nullableNumber",
        brief: "App::MakeupAcceptanceDaysBrief",
        detail: "App::MakeupAcceptanceDaysDesc",
        rule: true,
      },
      {
        key: "requestAcceptanceDays",
        kind: "nullableNumber",
        brief: "App::RequestAcceptanceDaysBrief",
        detail: "App::RequestAcceptanceDaysDesc",
        rule: true,
      },
    ],
  },
  {
    id: "due",
    title: "App::SettingsSection:Due",
    description: "App::SettingsSection:DueDesc",
    effect: "summarize",
    rows: [
      {
        key: "publicHolidayCountsAsAttendance",
        kind: "switch",
        brief: "App::PublicHolidayCountsAsAttendanceBrief",
        detail: "App::PublicHolidayCountsAsAttendanceHint",
        rule: true,
      },
      {
        key: "scheduledDaysCoverWholePeriod",
        kind: "switch",
        brief: "App::ScheduledDaysCoverWholePeriodBrief",
        detail: "App::ScheduledDaysCoverWholePeriodHint",
        rule: true,
      },
      {
        key: "scheduledDaysFollowGroupPattern",
        kind: "switch",
        brief: "App::ScheduledDaysFollowGroupPatternBrief",
        detail: "App::ScheduledDaysFollowGroupPatternHint",
        rule: true,
      },
    ],
  },
  {
    id: "leave",
    title: "App::SettingsSection:Leave",
    description: "App::SettingsSection:LeaveDesc",
    effect: "summarize",
    block: "leaveMatrix",
    rows: [],
  },
  {
    id: "overtime",
    title: "App::SettingsSection:Overtime",
    description: "App::SettingsSection:OvertimeDesc",
    rows: [
      {
        key: "saturdayOvertimePayTypes",
        kind: "payTypes",
        brief: "App::SaturdayOvertimePayTypesBrief",
        detail: "App::SaturdayOvertimePayTypesHint",
        effect: "recalc",
        rule: true,
      },
    ],
  },
  {
    id: "report",
    title: "App::SettingsSection:Report",
    description: "App::SettingsSection:ReportDesc",
    effect: "export",
    block: "penaltyLadder",
    rows: [
      {
        key: "hrReportMakeupCountIncludesMissingCards",
        kind: "switch",
        brief: "App::HrReportMakeupCountIncludesMissingCardsBrief",
        detail: "App::HrReportMakeupCountIncludesMissingCardsHint",
        rule: true,
      },
      {
        key: "hrReportFullAttendanceByWeekdayQuota",
        kind: "switch",
        brief: "App::HrReportFullAttendanceByWeekdayQuotaBrief",
        detail: "App::HrReportFullAttendanceByWeekdayQuotaHint",
        rule: true,
      },
    ],
  },
  {
    id: "misc",
    title: "App::SettingsSection:Misc",
    rows: [
      {
        key: "holidaysAutoFill",
        kind: "switch",
        brief: "App::HolidaysAutoFillBrief",
        detail: "App::HolidaysAutoFillHint",
        rule: true,
      },
      {
        key: "hrRosterRootDepartment",
        kind: "text",
        brief: "App::HrRosterRootDepartmentBrief",
        detail: "App::HrRosterRootDepartmentDesc",
      },
    ],
  },
  {
    id: "hint",
    title: "App::SettingsSection:Hint",
    description: "App::SettingsSection:HintDesc",
    rows: [
      {
        key: "consecutiveAbsenceHintDays",
        kind: "nullableNumber",
        brief: "App::ConsecutiveAbsenceHintDaysBrief",
        detail: "App::ConsecutiveAbsenceHintDaysDesc",
        rule: true,
      },
    ],
  },
];

/** 设置项标签的词条键：与字段名同形，只有默认考勤组的词条不带 Id。 */
export function labelKeyOf(key: SettingKey): string {
  if (key === "defaultAttendanceGroupId") return "App::DefaultAttendanceGroup";
  return `App::${key[0].toUpperCase()}${key.slice(1)}`;
}

/** 规则是否生效：开关看开没开，多选看选没选，可空数字看填没填。 */
export function isRuleOn(value: SettingsFormValues[SettingKey]): boolean {
  if (typeof value === "boolean") return value;
  if (Array.isArray(value)) return value.length > 0;
  if (typeof value === "number") return !Number.isNaN(value);
  return value !== null && value !== "";
}

/** 折事假只有第一档门槛与天数都填了才存在（第二档留空即只有一档）。 */
export function isPenaltyLadderOn(values: SettingsFormValues): boolean {
  const [threshold, days] = PENALTY_LADDER[0];
  return values[threshold] !== null && values[days] !== null;
}

function sameValue(a: unknown, b: unknown): boolean {
  if (Array.isArray(a) && Array.isArray(b)) {
    // 多选的先后次序不是设置的一部分
    return a.length === b.length && [...a].sort().join("\u0000") === [...b].sort().join("\u0000");
  }
  // NaN 是数字框清空后的值，两边都空不算改动
  return Object.is(a, b);
}

/** 与上次保存的值不同的项。 */
export function changedSettings(values: SettingsFormValues, saved: SettingsFormValues): SettingKey[] {
  return (Object.keys(saved) as SettingKey[]).filter((key) => !sameValue(values[key], saved[key]));
}

export function sectionKeys(section: SettingSectionMeta): SettingKey[] {
  const keys: SettingKey[] = section.rows.map((row) => row.key);
  if (section.block === "leaveMatrix") keys.push(...LEAVE_COLUMNS);
  if (section.block === "penaltyLadder") keys.push(...PENALTY_LADDER.flat());
  return keys;
}

/** 导航上的「已启用 / 总数」：只数规则，基准值不算；假别表每列算一条，折事假阶梯算一条。 */
export function sectionRuleTally(
  section: SettingSectionMeta,
  values: SettingsFormValues,
): { on: number; total: number } {
  const rules = section.rows.filter((row) => row.rule);
  let on = rules.filter((row) => isRuleOn(values[row.key])).length;
  let total = rules.length;
  if (section.block === "leaveMatrix") {
    total += LEAVE_COLUMNS.length;
    on += LEAVE_COLUMNS.filter((key) => values[key].length > 0).length;
  }
  if (section.block === "penaltyLadder") {
    total += 1;
    if (isPenaltyLadderOn(values)) on += 1;
  }
  return { on, total };
}

/** 保存这些改动之后要做的事，按「重算 → 汇总 → 导出」去重排列：重算覆盖汇总，但两者都列出由 HR 自己看。 */
export function effectsOf(keys: SettingKey[]): SettingEffect[] {
  const found = new Set<SettingEffect>();
  for (const section of SETTING_SECTIONS) {
    const owned = new Set(sectionKeys(section));
    for (const key of keys) {
      if (!owned.has(key)) continue;
      const effect = section.rows.find((row) => row.key === key)?.effect ?? section.effect;
      if (effect) found.add(effect);
    }
  }
  return (["recalc", "summarize", "export"] as const).filter((effect) => found.has(effect));
}
