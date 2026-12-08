import type { JcStackAttendancePolicyShiftDto } from "@/api/models";
import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import {
  postApiAttendanceShiftsBody,
  postApiAttendanceShiftsBodyCodeMax,
  postApiAttendanceShiftsBodyEarlyLeaveToleranceMinutesMax,
  postApiAttendanceShiftsBodyEarlyLeaveToleranceMinutesMin,
  postApiAttendanceShiftsBodyLateToleranceMinutesMax,
  postApiAttendanceShiftsBodyLateToleranceMinutesMin,
  postApiAttendanceShiftsBodyNameMax,
} from "@/api/schemas/shift/shift";

import { type PolicyVersionFormValues, policyVersionShape, versionSaveIssue } from "@/components/attendance/policy-version";
import { toDayTimeInput, toDayTimeSpan } from "@/components/attendance/time";

export {
  toDayTimeInput,
  toDayTimeSpan,
  toTimeInput,
  toTimeSpan,
} from "@/components/attendance/time";

export interface SegmentValue {
  start: string;
  startNextDay: boolean;
  end: string;
  endNextDay: boolean;
}

export interface ShiftFormValues extends PolicyVersionFormValues {
  code: string;
  name: string;
  type: string;
  /** 分类色序号；0 表示新建时由后端挑用得最少的一种。 */
  colorIndex: number;
  /** NaN 表示未填。 */
  lateToleranceMinutes: number;
  earlyLeaveToleranceMinutes: number;
  /** 空串表示未选。 */
  requiredPunchCount: "" | (typeof REQUIRED_PUNCH_COUNTS)[number];
  flexInStart: string;
  flexInEnd: string;
  /** NaN 表示未填。 */
  workDurationMinutes: number;
  lunchStart: string;
  lunchEnd: string;
  overtimeStartTime: string;
  overtimeStartTimeNextDay: boolean;
  punchWindowStart: string;
  punchWindowEnd: string;
  punchWindowEndNextDay: boolean;
  segments: SegmentValue[];
  /** 班内休息：不打卡、不计工时的时段，只有固定班能配。 */
  restBreaks: SegmentValue[];
}

/** 加班起算时刻与班段同一套表示：次日勾选对应后端超过 24 小时的 TimeSpan（"1.06:00:00"）。 */
export function toOvertimeStartSpan(value: {
  overtimeStartTime: string;
  overtimeStartTimeNextDay: boolean;
}): string | undefined {
  return toDayTimeSpan(value.overtimeStartTime, value.overtimeStartTimeNextDay);
}

export function toOvertimeStartFields(span: string | null | undefined): {
  overtimeStartTime: string;
  overtimeStartTimeNextDay: boolean;
} {
  const { time, nextDay } = toDayTimeInput(span);
  return { overtimeStartTime: time, overtimeStartTimeNextDay: nextDay };
}

/** 弹性班打卡次数只有两种：2 次只打上下班，4 次按休息时段（没配休息就按半天分界）拆成上下午两段；后端拒绝其它值。 */
export const REQUIRED_PUNCH_COUNTS = ["2", "4"] as const;

/** 值取自表单的字符串枚举：0 固定班、1 弹性班、2 自由打卡。 */
/** 「21:00 ~ 次日 06:00」。后端把跨零点的时刻存成超过 24 小时的 TimeSpan，表单拆成「时刻 + 次日」
 *  两个控件，读的时候要再拼回一句话——否则光看两个控件读不出这一段到底跨没跨天。
 *  两端未填齐时不显示。 */
export function formatTimeRange(
  start: string,
  startNextDay: boolean,
  end: string,
  endNextDay: boolean,
  nextDayLabel: string,
): string {
  if (!start || !end) return "";
  const at = (time: string, nextDay: boolean) => (nextDay ? `${nextDayLabel} ${time}` : time);
  return `${at(start, startNextDay)} ~ ${at(end, endNextDay)}`;
}

/** 打卡窗口的起点按定义就在当天，只有终点可能跨到次日。 */
export function formatPunchWindow(start: string, end: string, endNextDay: boolean, nextDayLabel: string): string {
  return formatTimeRange(start, false, end, endNextDay, nextDayLabel);
}

/** 后端把 TimeSpan 序列化成 "HH:mm:ss"，超过 24 小时是 "d.HH:mm:ss"；小数点只在第一个冒号之前才是天分隔符。 */
function spanMinutes(value: string | null | undefined): number | null {
  if (!value) return null;
  const dot = value.indexOf(".");
  const colon = value.indexOf(":");
  const hasDays = dot > 0 && colon > 0 && dot < colon;
  const [hours, minutes] = (hasDays ? value.slice(dot + 1) : value).split(":");
  const total = (hasDays ? Number(value.slice(0, dot)) * 1440 : 0) + Number(hours) * 60 + Number(minutes);
  return Number.isFinite(total) ? total : null;
}

/** 净工时与在岗跨度。两数相等说明这个班次没有扣除任何休息——整天班这样配多半是漏了午休。
 *  自由打卡班没有班次时段，返回 null。 */
export function shiftWorkSpan(
  shift: Pick<JcStackAttendancePolicyShiftDto, "type" | "segments" | "workDurationMinutes" | "lunchStart" | "lunchEnd" | "restBreaks">,
): { net: number; span: number } | null {
  if (shift.type === 2) return null;
  const restStart = spanMinutes(shift.lunchStart);
  const restEnd = spanMinutes(shift.lunchEnd);
  const restLength = restStart !== null && restEnd !== null ? Math.max(0, restEnd - restStart) : 0;

  if (shift.type === 1) {
    const net = shift.workDurationMinutes;
    return net == null ? null : { net, span: net + restLength };
  }

  const segments = (shift.segments ?? [])
    .map((s) => [spanMinutes(s.start), spanMinutes(s.end)] as const)
    .filter((pair): pair is readonly [number, number] => pair[0] !== null && pair[1] !== null);
  if (segments.length === 0) return null;
  // 落在段与段之间的休息与任何班段都不相交，减出来是零，不会重复扣
  const rests = [
    [restStart, restEnd] as const,
    ...(shift.restBreaks ?? []).map((b) => [spanMinutes(b.start), spanMinutes(b.end)] as const),
  ].filter((pair): pair is readonly [number, number] => pair[0] !== null && pair[1] !== null);
  const net = segments.reduce((sum, [start, end]) => {
    const rest = rests.reduce((total, [a, b]) => total + Math.max(0, Math.min(end, b) - Math.max(start, a)), 0);
    return sum + (end - start) - rest;
  }, 0);
  const span = Math.max(...segments.map(([, end]) => end)) - Math.min(...segments.map(([start]) => start));
  return { net, span };
}

/** 打卡窗口三种类型都能配：自由打卡的窗口就是「一天从几点到几点」。自由打卡配休息没有意义，后端也会拒，表单隐藏。
 *  休息时段对固定班与弹性班都要给：单段班次没有段间隙可用，只能靠这两个字段表达。 */
export function shiftFieldVisibility(type: string): { segments: boolean; flexible: boolean; rest: boolean } {
  return { segments: type === "0", flexible: type === "1", rest: type !== "2" };
}

const segmentSchema = z.object({
  start: z.string(),
  startNextDay: z.boolean(),
  end: z.string(),
  endNextDay: z.boolean(),
});

/**
 * 以生成的 body schema 为基底，写入侧没被重声明的字段原样继承后端约束。
 * 重声明的三类字段各有各的理由：
 * type 是 SelectField 的字符串值域，与生成侧的数字字面量联合不兼容，omit 后重来；
 * code/name 要补 trim 与本地化必填消息——生成侧的 min(0) 会放行空串——长度上限从生成的
 * 常量取，不要写字面量；其余可空字段在表单里恒有值（空串或 0），故收紧成必填以匹配表单值类型。
 * 迟到 / 早退容忍是判罚口径，新建时留空（NaN）由 HR 填，填 0 才是「不容忍」；
 * 弹性班打卡次数只有 2、4 两种，用下拉的字符串值域，空串表示未选。
 * 净工时同样新建留空（NaN）；只有弹性班要填，其它类型放行 NaN，由 superRefine 按类型拦。
 */
export function createShiftSchema(L: Localize) {
  return postApiAttendanceShiftsBody
    .omit({ type: true, segments: true, restBreaks: true })
    .extend({
      type: z.string(),
      colorIndex: z.number(),
      code: z
        .string()
        .trim()
        .min(1, L("App::ShiftCodeRequired"))
        .max(postApiAttendanceShiftsBodyCodeMax),
      name: z
        .string()
        .trim()
        .min(1, L("App::ShiftNameRequired"))
        .max(postApiAttendanceShiftsBodyNameMax),
      lateToleranceMinutes: z
        .number(L("App::ToleranceRequired"))
        .min(postApiAttendanceShiftsBodyLateToleranceMinutesMin)
        .max(postApiAttendanceShiftsBodyLateToleranceMinutesMax),
      earlyLeaveToleranceMinutes: z
        .number(L("App::ToleranceRequired"))
        .min(postApiAttendanceShiftsBodyEarlyLeaveToleranceMinutesMin)
        .max(postApiAttendanceShiftsBodyEarlyLeaveToleranceMinutesMax),
      requiredPunchCount: z.enum(["", ...REQUIRED_PUNCH_COUNTS]),
      flexInStart: z.string(),
      flexInEnd: z.string(),
      workDurationMinutes: z.union([z.number(), z.nan()]),
      lunchStart: z.string(),
      lunchEnd: z.string(),
      overtimeStartTime: z.string(),
      overtimeStartTimeNextDay: z.boolean(),
      punchWindowStart: z.string(),
      punchWindowEnd: z.string(),
      punchWindowEndNextDay: z.boolean(),
      segments: z.array(segmentSchema),
      restBreaks: z.array(segmentSchema),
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
      if (shiftFieldVisibility(value.type).flexible && value.requiredPunchCount === "") {
        ctx.addIssue({
          code: "custom",
          path: ["requiredPunchCount"],
          message: L("App::RequiredPunchCountRequired"),
        });
      }
      if (shiftFieldVisibility(value.type).flexible && Number.isNaN(value.workDurationMinutes)) {
        ctx.addIssue({
          code: "custom",
          path: ["workDurationMinutes"],
          message: L("App::WorkDurationRequired"),
        });
      }
    });
}
