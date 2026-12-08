import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import type {
  JcStackAttendancePolicyCreateUpdateRequestPolicyDto,
  JcStackAttendancePolicyRequestPolicyDto,
} from "@/api/models";
import { postApiAttendanceRequestPoliciesBody } from "@/api/schemas/request-policy/request-policy";

export const REQUEST_KIND_KEYS: Record<number, string> = {
  0: "App::RequestKind:Leave",
  1: "App::RequestKind:Outing",
  2: "App::RequestKind:BusinessTrip",
};

/** 后端枚举取值，表单里一律用字符串值域，提交前再 Number() 回去。 */
export const LEAVE_TYPE_KEYS: Record<number, string> = {
  0: "App::LeaveType:Sick",
  1: "App::LeaveType:Annual",
  2: "App::LeaveType:Personal",
  3: "App::LeaveType:Maternity",
  4: "App::LeaveType:Paternity",
  5: "App::LeaveType:Bereavement",
  6: "App::LeaveType:Marriage",
  7: "App::LeaveType:WorkInjury",
  8: "App::LeaveType:CompensatoryTime",
  9: "App::LeaveType:CompanyAnnual",
  99: "App::LeaveType:Other",
};

export const DURATION_BASIS_KEYS: Record<number, string> = {
  0: "App::DurationBasis:ScheduledWorkdays",
  1: "App::DurationBasis:CalendarDays",
};

/** 计量单位，与后端 `DurationUnit` 一致；对应企微假别的「请假单位」。 */
export const DURATION_UNIT_KEYS: Record<number, string> = {
  0: "App::DurationUnit:Hours",
  1: "App::DurationUnit:Days",
};

/** 按天时的起步，以半天为单位，与后端 `MinimumHalfDays` 一致。 */
export const DAY_MINIMUM_KEYS: Record<number, string> = {
  0: "App::DayMinimum:None",
  1: "App::DayMinimum:Half",
  2: "App::DayMinimum:Whole",
};

export const ROUNDING_MODE_KEYS: Record<number, string> = {
  0: "App::RoundingMode:Up",
  1: "App::RoundingMode:Nearest",
  2: "App::RoundingMode:Down",
};

export function enumOptions(keys: Record<number, string>, L: Localize) {
  return Object.entries(keys).map(([value, key]) => ({ value, label: L(key) }));
}

/**
 * 生成侧把可空字段标成 optional，而表单里它们恒有值，故收紧成必填以匹配表单值类型；
 * 数值字段用 `.unwrap()` 剥掉 optional，保留生成的上下限；
 * `leaveType` 仅在 `kind` 为请假（"0"）时必填，其余类型不应提交假别，用 `superRefine` 表达
 * 这条与后端一致的约束（后端会拒绝假别与类型不匹配的组合）。
 */
export function createRequestPolicySchema(L: Localize) {
  return postApiAttendanceRequestPoliciesBody
    .omit({ kind: true, leaveType: true, durationBasis: true, roundingMode: true, unit: true, minimumHalfDays: true })
    .extend({
      kind: z.string(),
      leaveType: z.string(),
      durationBasis: z.string(),
      roundingMode: z.string(),
      unit: z.string(),
      countOutsideShift: z.boolean(),
      minimumHalfDays: z.string(),
      minimumMinutes: postApiAttendanceRequestPoliciesBody.shape.minimumMinutes.unwrap(),
      roundingMinutes: postApiAttendanceRequestPoliciesBody.shape.roundingMinutes.unwrap(),
      deductLunch: z.boolean(),
    })
    .superRefine((value, ctx) => {
      if (value.kind === "0" && value.leaveType === "") {
        ctx.addIssue({
          code: "custom",
          path: ["leaveType"],
          message: L("App::LeaveTypeRequired"),
        });
      }
    });
}

export interface RequestPolicyFormValues {
  kind: string;
  leaveType: string;
  durationBasis: string;
  minimumMinutes: number;
  roundingMinutes: number;
  roundingMode: string;
  deductLunch: boolean;
  unit: string;
  countOutsideShift: boolean;
  minimumHalfDays: string;
}

/**
 * 新建时与后端「没有配置口径」（DurationPolicy.None）一致：不起步、不取整、不扣午休。
 * 假别不预选——选哪个假别决定这条口径管谁，只能由 HR 自己挑。
 */
export const EMPTY_REQUEST_POLICY_VALUES: RequestPolicyFormValues = {
  kind: "0",
  leaveType: "",
  durationBasis: "0",
  minimumMinutes: 0,
  roundingMinutes: 0,
  roundingMode: "0",
  deductLunch: false,
  unit: "0",
  countOutsideShift: false,
  minimumHalfDays: "0",
};

/** 生成侧把后端的非空字段也标成 optional；缺省时按「没有配置口径」处理，不另立一份业务数值。 */
export function toValues(
  record: JcStackAttendancePolicyRequestPolicyDto,
): RequestPolicyFormValues {
  return {
    kind: String(record.kind ?? 0),
    leaveType: record.leaveType === undefined ? "" : String(record.leaveType),
    durationBasis: record.durationBasis === undefined ? "" : String(record.durationBasis),
    minimumMinutes: record.minimumMinutes ?? EMPTY_REQUEST_POLICY_VALUES.minimumMinutes,
    roundingMinutes: record.roundingMinutes ?? EMPTY_REQUEST_POLICY_VALUES.roundingMinutes,
    roundingMode: record.roundingMode === undefined ? EMPTY_REQUEST_POLICY_VALUES.roundingMode : String(record.roundingMode),
    deductLunch: record.deductLunch ?? EMPTY_REQUEST_POLICY_VALUES.deductLunch,
    unit: record.unit === undefined ? EMPTY_REQUEST_POLICY_VALUES.unit : String(record.unit),
    countOutsideShift: record.countOutsideShift ?? false,
    minimumHalfDays: String(record.minimumHalfDays ?? 0),
  };
}

export function toInput(
  value: RequestPolicyFormValues,
): JcStackAttendancePolicyCreateUpdateRequestPolicyDto {
  const kind = Number(value.kind) as JcStackAttendancePolicyCreateUpdateRequestPolicyDto["kind"];
  // 按天时分钟起步与取整不生效，不把表单里藏着的旧值发出去；按天起步只在按天时有
  const byDay = kind === 0 && value.unit === "1";
  return {
    kind,
    // 非请假类型不携带假别；后端校验假别与类型不一致时会拒绝
    leaveType:
      kind === 0
        ? (Number(value.leaveType) as JcStackAttendancePolicyCreateUpdateRequestPolicyDto["leaveType"])
        : undefined,
    durationBasis:
      kind === 0
        ? (Number(
            value.durationBasis,
          ) as JcStackAttendancePolicyCreateUpdateRequestPolicyDto["durationBasis"])
        : undefined,
    minimumMinutes: byDay ? 0 : value.minimumMinutes,
    roundingMinutes: byDay ? 0 : value.roundingMinutes,
    roundingMode: Number(
      value.roundingMode,
    ) as JcStackAttendancePolicyCreateUpdateRequestPolicyDto["roundingMode"],
    deductLunch: value.deductLunch,
    // 按天计量与班外照单据计入只有请假有，后端对外出、出差会拒绝
    unit: (kind === 0 ? Number(value.unit) : 0) as JcStackAttendancePolicyCreateUpdateRequestPolicyDto["unit"],
    countOutsideShift: kind === 0 && value.unit !== "1" && value.countOutsideShift,
    minimumHalfDays: byDay ? Number(value.minimumHalfDays) : 0,
  };
}
