import type { RequestPolicyFormValues } from "@/routes/_layout/_authed/request-policies/-request-policy-form";

type TrialInput = Pick<
  RequestPolicyFormValues,
  "kind" | "unit" | "durationBasis" | "minimumMinutes" | "roundingMinutes" | "roundingMode" | "minimumHalfDays"
>;

/** 按天计量只有请假有；外出、出差恒按小时。 */
export function isByDay(values: Pick<RequestPolicyFormValues, "kind" | "unit">): boolean {
  return values.kind === "0" && values.unit === "1";
}

/** 步长 0 与 1 都是「不取整」：后端按 `Math.Max(1, 步长)` 取整，1 分钟一档等于按实际。 */
export function isUnrounded(values: Pick<RequestPolicyFormValues, "roundingMinutes">): boolean {
  return !(values.roundingMinutes > 1);
}

/** 按小时计的有效时长，同后端 `DurationPolicy.Apply`：先按步长与方向取整，再与起步取大；原始为 0 不起步。 */
export function applyHourPolicy(values: TrialInput, rawMinutes: number): number {
  if (rawMinutes <= 0) return 0;
  const step = Math.max(1, Number.isNaN(values.roundingMinutes) ? 1 : values.roundingMinutes);
  const rounded =
    values.roundingMode === "0"
      ? Math.ceil(rawMinutes / step) * step
      : values.roundingMode === "2"
        ? Math.floor(rawMinutes / step) * step
        : Math.floor((rawMinutes + Math.floor(step / 2)) / step) * step;
  return Math.max(rounded, Number.isNaN(values.minimumMinutes) ? 0 : values.minimumMinutes);
}

export type TrialReason =
  | "actual"
  | "minimum"
  | "rounding"
  | "halfDay"
  | "bothHalves"
  | "wholeDay"
  | "restCounted"
  | "restSkipped";

export interface TrialRow {
  /** 按小时是单据分钟数；按天是示例班次里的一段时间，见 `DAY_CASES`。 */
  case: string;
  raw: number;
  counted: number;
  reason: TrialReason;
}

const HOUR_CASES = [20, 60, 85, 130];

/** 按天的试算用一个上午、下午各 4 小时的示例班次；实际核算按员工当天的班切半天。 */
export const SAMPLE_HALF_DAY = 240;
const DAY_CASES = [
  { case: "morningHour", am: 60, pm: 0 },
  { case: "acrossNoon", am: 180, pm: 90 },
  { case: "wholeDay", am: 240, pm: 240 },
];

/**
 * 几档典型单据按这条口径各计多少、为什么。按天的半天起步同后端时间轴切法：碰到哪个半天就按那个半天整段计。
 * 最后一行是休息日：按自然日计的请假在休息日也记一天标准工时，按排班工作日的不计。
 */
export function policyTrial(values: TrialInput): TrialRow[] {
  if (!isByDay(values)) {
    return HOUR_CASES.map((raw) => {
      const counted = applyHourPolicy(values, raw);
      const reason: TrialReason =
        counted === raw
          ? "actual"
          : raw < values.minimumMinutes && counted === values.minimumMinutes
            ? "minimum"
            : "rounding";
      return { case: String(raw), raw, counted, reason };
    });
  }
  const rows: TrialRow[] = DAY_CASES.map(({ case: name, am, pm }) => {
    const raw = am + pm;
    if (values.minimumHalfDays === "2") return { case: name, raw, counted: SAMPLE_HALF_DAY * 2, reason: "wholeDay" };
    if (values.minimumHalfDays === "1") {
      const counted = (am > 0 ? SAMPLE_HALF_DAY : 0) + (pm > 0 ? SAMPLE_HALF_DAY : 0);
      return { case: name, raw, counted, reason: am > 0 && pm > 0 ? "bothHalves" : "halfDay" };
    }
    return { case: name, raw, counted: raw, reason: "actual" };
  });
  const calendar = values.durationBasis === "1";
  rows.push({
    case: "restDay",
    raw: 0,
    counted: calendar ? SAMPLE_HALF_DAY * 2 : 0,
    reason: calendar ? "restCounted" : "restSkipped",
  });
  return rows;
}
