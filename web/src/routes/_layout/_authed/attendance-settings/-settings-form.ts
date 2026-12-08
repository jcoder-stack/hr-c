import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import type {
  JcStackAttendanceDirectoryPayType,
  JcStackAttendanceRequestLeaveType,
  JcStackAttendanceSettingsAttendanceSettingsDto,
} from "@/api/models";
import { putApiAttendanceSettingsBody } from "@/api/schemas/attendance-settings/attendance-settings";
import { toTimeInput, toTimeSpan } from "@/components/attendance/time";

export interface SettingsFormValues {
  periodStartDay: number;
  scheduleHorizonMonths: number;
  scheduleHorizonAutoRoll: boolean;
  scheduleWindowToleranceHours: number;
  standardWorkdayMinutes: number;
  halfDaySplitTime: string;
  defaultAttendanceGroupId: string;
  makeupAcceptanceDays: number | null;
  requestAcceptanceDays: number | null;
  exemptHireDate: boolean;
  exemptLeaveDate: boolean;
  holidaysAutoFill: boolean;
  halfDayByWorkMinutes: boolean;
  multiSegmentWorkByOuterPunches: boolean;
  segmentWorkByOnePunch: boolean;
  deductRaisedLeaveFromWork: boolean;
  publicHolidayCountsAsAttendance: boolean;
  scheduledDaysCoverWholePeriod: boolean;
  scheduledDaysFollowGroupPattern: boolean;
  /** LeaveType 的字符串值。 */
  leaveTypesCountedAsAttendance: string[];
  leaveTypesCountedAsAttendanceGeneralHourly: string[];
  leaveTypesCountedAsAttendanceGeneralHourlyWeekday: string[];
  leaveTypesCountedAsAttendanceHourly: string[];
  leaveTypesCountedAsAttendancePiece: string[];
  hrReportLateEarlyPenaltyThresholdMinutes: number | null;
  hrReportLateEarlyPenaltyDays: number | null;
  hrReportLateEarlyPenaltySecondThresholdMinutes: number | null;
  hrReportLateEarlyPenaltySecondDays: number | null;
  hrReportMakeupCountIncludesMissingCards: boolean;
  hrReportFullAttendanceByWeekdayQuota: boolean;
  /** PayType 的字符串值。 */
  saturdayOvertimePayTypes: string[];
  hrRosterRootDepartment: string;
  consecutiveAbsenceHintDays: number | null;
}

/**
 * 只接受已加载的 DTO：表单的 defaultValues 只在首渲时生效，加载前拿回退值渲染，
 * 数据回来后表单仍显示回退值，HR 一点保存就把它写回后端。
 * 生成侧把后端的非空字段也标成 optional；万一缺了，数值与时刻留空交给校验拦下，
 * 不补一个业务值。开关没有留空态，缺省按关。
 */
export function toValues(dto: JcStackAttendanceSettingsAttendanceSettingsDto): SettingsFormValues {
  return {
    periodStartDay: dto.periodStartDay ?? Number.NaN,
    scheduleHorizonMonths: dto.scheduleHorizonMonths ?? Number.NaN,
    scheduleHorizonAutoRoll: dto.scheduleHorizonAutoRoll ?? false,
    scheduleWindowToleranceHours: dto.scheduleWindowToleranceHours ?? Number.NaN,
    standardWorkdayMinutes: dto.standardWorkdayMinutes ?? Number.NaN,
    halfDaySplitTime: toTimeInput(dto.halfDaySplitTime),
    defaultAttendanceGroupId: dto.defaultAttendanceGroupId ?? "",
    makeupAcceptanceDays: dto.makeupAcceptanceDays ?? null,
    requestAcceptanceDays: dto.requestAcceptanceDays ?? null,
    // 后端读取时总会填值，这里只是类型兜底
    exemptHireDate: dto.exemptHireDate ?? false,
    exemptLeaveDate: dto.exemptLeaveDate ?? false,
    holidaysAutoFill: dto.holidaysAutoFill ?? false,
    halfDayByWorkMinutes: dto.halfDayByWorkMinutes ?? false,
    multiSegmentWorkByOuterPunches: dto.multiSegmentWorkByOuterPunches ?? false,
    segmentWorkByOnePunch: dto.segmentWorkByOnePunch ?? false,
    deductRaisedLeaveFromWork: dto.deductRaisedLeaveFromWork ?? false,
    publicHolidayCountsAsAttendance: dto.publicHolidayCountsAsAttendance ?? false,
    scheduledDaysCoverWholePeriod: dto.scheduledDaysCoverWholePeriod ?? false,
    scheduledDaysFollowGroupPattern: dto.scheduledDaysFollowGroupPattern ?? false,
    leaveTypesCountedAsAttendance: (dto.leaveTypesCountedAsAttendance ?? []).map(String),
    leaveTypesCountedAsAttendanceGeneralHourly: (dto.leaveTypesCountedAsAttendanceGeneralHourly ?? []).map(String),
    leaveTypesCountedAsAttendanceGeneralHourlyWeekday: (dto.leaveTypesCountedAsAttendanceGeneralHourlyWeekday ?? []).map(String),
    leaveTypesCountedAsAttendanceHourly: (dto.leaveTypesCountedAsAttendanceHourly ?? []).map(String),
    leaveTypesCountedAsAttendancePiece: (dto.leaveTypesCountedAsAttendancePiece ?? []).map(String),
    // 两个数都留空即没有这条规则，不预填
    hrReportLateEarlyPenaltyThresholdMinutes: dto.hrReportLateEarlyPenaltyThresholdMinutes ?? null,
    hrReportLateEarlyPenaltyDays: dto.hrReportLateEarlyPenaltyDays ?? null,
    hrReportLateEarlyPenaltySecondThresholdMinutes: dto.hrReportLateEarlyPenaltySecondThresholdMinutes ?? null,
    hrReportLateEarlyPenaltySecondDays: dto.hrReportLateEarlyPenaltySecondDays ?? null,
    hrReportMakeupCountIncludesMissingCards: dto.hrReportMakeupCountIncludesMissingCards ?? false,
    hrReportFullAttendanceByWeekdayQuota: dto.hrReportFullAttendanceByWeekdayQuota ?? false,
    saturdayOvertimePayTypes: (dto.saturdayOvertimePayTypes ?? []).map(String),
    hrRosterRootDepartment: dto.hrRosterRootDepartment ?? "",
    consecutiveAbsenceHintDays: dto.consecutiveAbsenceHintDays ?? null,
  };
}

function toLeaveTypes(values: string[]): JcStackAttendanceRequestLeaveType[] {
  return values.map((type) => Number(type) as JcStackAttendanceRequestLeaveType);
}

export function toInput(value: SettingsFormValues): JcStackAttendanceSettingsAttendanceSettingsDto {
  return {
    periodStartDay: value.periodStartDay,
    scheduleHorizonMonths: value.scheduleHorizonMonths,
    scheduleHorizonAutoRoll: value.scheduleHorizonAutoRoll,
    scheduleWindowToleranceHours: value.scheduleWindowToleranceHours,
    standardWorkdayMinutes: value.standardWorkdayMinutes,
    halfDaySplitTime: toTimeSpan(value.halfDaySplitTime),
    // 空串表示不指定默认组，后端收的是可空 Guid
    defaultAttendanceGroupId: value.defaultAttendanceGroupId || undefined,
    makeupAcceptanceDays: value.makeupAcceptanceDays,
    requestAcceptanceDays: value.requestAcceptanceDays,
    exemptHireDate: value.exemptHireDate,
    exemptLeaveDate: value.exemptLeaveDate,
    holidaysAutoFill: value.holidaysAutoFill,
    halfDayByWorkMinutes: value.halfDayByWorkMinutes,
    multiSegmentWorkByOuterPunches: value.multiSegmentWorkByOuterPunches,
    segmentWorkByOnePunch: value.segmentWorkByOnePunch,
    deductRaisedLeaveFromWork: value.deductRaisedLeaveFromWork,
    publicHolidayCountsAsAttendance: value.publicHolidayCountsAsAttendance,
    scheduledDaysCoverWholePeriod: value.scheduledDaysCoverWholePeriod,
    scheduledDaysFollowGroupPattern: value.scheduledDaysFollowGroupPattern,
    leaveTypesCountedAsAttendance: toLeaveTypes(value.leaveTypesCountedAsAttendance),
    leaveTypesCountedAsAttendanceGeneralHourly: toLeaveTypes(value.leaveTypesCountedAsAttendanceGeneralHourly),
    leaveTypesCountedAsAttendanceGeneralHourlyWeekday: toLeaveTypes(value.leaveTypesCountedAsAttendanceGeneralHourlyWeekday),
    leaveTypesCountedAsAttendanceHourly: toLeaveTypes(value.leaveTypesCountedAsAttendanceHourly),
    leaveTypesCountedAsAttendancePiece: toLeaveTypes(value.leaveTypesCountedAsAttendancePiece),
    // 数值恒发送：null 即清除，不能发 0
    hrReportLateEarlyPenaltyThresholdMinutes: value.hrReportLateEarlyPenaltyThresholdMinutes,
    hrReportLateEarlyPenaltyDays: value.hrReportLateEarlyPenaltyDays,
    hrReportLateEarlyPenaltySecondThresholdMinutes: value.hrReportLateEarlyPenaltySecondThresholdMinutes,
    hrReportLateEarlyPenaltySecondDays: value.hrReportLateEarlyPenaltySecondDays,
    hrReportMakeupCountIncludesMissingCards: value.hrReportMakeupCountIncludesMissingCards,
    hrReportFullAttendanceByWeekdayQuota: value.hrReportFullAttendanceByWeekdayQuota,
    saturdayOvertimePayTypes: value.saturdayOvertimePayTypes.map((v) => Number(v) as JcStackAttendanceDirectoryPayType),
    // 恒发送：后端 null 表示保持原值，空串才是清除
    hrRosterRootDepartment: value.hrRosterRootDepartment.trim(),
    // 恒发送：null 即不提醒
    consecutiveAbsenceHintDays: value.consecutiveAbsenceHintDays,
  };
}

/**
 * 数值字段的上下限、布尔开关字段直接继承生成的 body schema（后端政策约束），不重复手写；
 * 生成侧因请求体可省略而把它们标成 optional，`.required()` 只补上「表单恒有值」这层，
 * min/max 不受影响。其余字段在表单里恒有值（时间字符串、下拉的字符串枚举），
 * 故补上必填与类型收紧；`makeupAcceptanceDays`、`requestAcceptanceDays` 恒有值但允许 `null`（留空即不设截止），
 * 不进 `.required()` 名单，直接沿用生成 schema 的 nullish 定义。
 * 数值字段暂无本地化的范围文案词条，越界时落回 zod 默认英文消息。
 * `exemptHireDate`、`exemptLeaveDate`、`holidaysAutoFill`、`publicHolidayCountsAsAttendance` 生成侧是 nullish（可省略且可空），`.required()` 只去掉外层的可省略，
 * 去不掉可空这层，故不进 pick 名单，直接在 extend 里写成表单恒有值的 `z.boolean()`。
 */
export function createSettingsSchema(L: Localize) {
  return putApiAttendanceSettingsBody
    .pick({
      periodStartDay: true,
      scheduleHorizonMonths: true,
      scheduleHorizonAutoRoll: true,
      scheduleWindowToleranceHours: true,
      standardWorkdayMinutes: true,
    })
    .required()
    .extend({
      halfDaySplitTime: z.string().min(1, L("Form:Required")),
      defaultAttendanceGroupId: z.string(),
      // 可空但表单里恒有值(null 或数字),不入 pick().required() 名单;取生成 schema 的
      // min/max + nullable 校验,剥掉外层 optional(表单值不会是 undefined)
      makeupAcceptanceDays: putApiAttendanceSettingsBody.shape.makeupAcceptanceDays.unwrap(),
      requestAcceptanceDays: putApiAttendanceSettingsBody.shape.requestAcceptanceDays.unwrap(),
      exemptHireDate: z.boolean(),
      exemptLeaveDate: z.boolean(),
      holidaysAutoFill: z.boolean(),
      halfDayByWorkMinutes: z.boolean(),
      multiSegmentWorkByOuterPunches: z.boolean(),
      segmentWorkByOnePunch: z.boolean(),
      deductRaisedLeaveFromWork: z.boolean(),
      publicHolidayCountsAsAttendance: z.boolean(),
      scheduledDaysCoverWholePeriod: z.boolean(),
      scheduledDaysFollowGroupPattern: z.boolean(),
      leaveTypesCountedAsAttendance: z.array(z.string()),
      leaveTypesCountedAsAttendanceGeneralHourly: z.array(z.string()),
      leaveTypesCountedAsAttendanceGeneralHourlyWeekday: z.array(z.string()),
      leaveTypesCountedAsAttendanceHourly: z.array(z.string()),
      leaveTypesCountedAsAttendancePiece: z.array(z.string()),
      hrReportLateEarlyPenaltyThresholdMinutes: putApiAttendanceSettingsBody.shape.hrReportLateEarlyPenaltyThresholdMinutes
        .unwrap()
        .refine((v) => v === null || Number.isInteger(v)),
      hrReportLateEarlyPenaltyDays: putApiAttendanceSettingsBody.shape.hrReportLateEarlyPenaltyDays.unwrap(),
      hrReportLateEarlyPenaltySecondThresholdMinutes: putApiAttendanceSettingsBody.shape.hrReportLateEarlyPenaltySecondThresholdMinutes
        .unwrap()
        .refine((v) => v === null || Number.isInteger(v)),
      hrReportLateEarlyPenaltySecondDays: putApiAttendanceSettingsBody.shape.hrReportLateEarlyPenaltySecondDays.unwrap(),
      hrReportMakeupCountIncludesMissingCards: z.boolean(),
      hrReportFullAttendanceByWeekdayQuota: z.boolean(),
      saturdayOvertimePayTypes: z.array(z.string()),
      // 表单恒有值（空串表示未设置），沿用生成 schema 的长度上限，剥掉可空可省略
      hrRosterRootDepartment: putApiAttendanceSettingsBody.shape.hrRosterRootDepartment
        .unwrap()
        .unwrap(),
      consecutiveAbsenceHintDays: putApiAttendanceSettingsBody.shape.consecutiveAbsenceHintDays
        .unwrap()
        .refine((v) => v === null || Number.isInteger(v)),
    });
}
