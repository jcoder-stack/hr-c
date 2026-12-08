import { formatHours, formatMinutes } from "@/components/attendance/time";
import {
  LEAVE_TYPE_KEYS,
  REQUEST_KIND_KEYS,
} from "@/routes/_layout/_authed/request-policies/-request-policy-form";

/** 与后端 `RequestAdjustmentReason` 的整数值一致。 */
export const ADJUSTMENT_REASON = {
  Rounding: 0,
  Minimum: 1,
  MinimumLimited: 2,
  Unconfigured: 3,
  Unexplained: 4,
  ContiguousMinimum: 5,
  FragmentedTime: 6,
  HalfDay: 7,
  StatedChosen: 8,
  OutsideShift: 9,
} as const;

/** 取整方向，与后端 `RoundingMode` 一致。 */
const ROUNDING_MODE_KEYS: Record<number, string> = {
  0: "App::RoundingMode:Up",
  1: "App::RoundingMode:Nearest",
  2: "App::RoundingMode:Down",
};

/** 只用到 `Localize` 的调用签名，测试里不必伪造 `plural` 与 `has`。 */
export type Translate = (key: string, ...args: unknown[]) => string;

const KIND_LEAVE = 0;

/** 请假写假别，外出、出差写类型。 */
export function requestKindLabel(
  kind: number | undefined,
  leaveType: number | undefined,
  L: Translate,
): string {
  if (kind === KIND_LEAVE && leaveType !== undefined && LEAVE_TYPE_KEYS[leaveType]) {
    return L(LEAVE_TYPE_KEYS[leaveType]);
  }
  const key = kind === undefined ? undefined : REQUEST_KIND_KEYS[kind];
  return key ? L(key) : "";
}

export interface AdjustmentInput {
  reasons?: number[] | null;
  minimumMinutes?: number | null;
  roundingMinutes?: number | null;
  roundingMode?: number;
  chainMinutes?: number | null;
  minimumHalfDays?: number | null;
  outsideShiftMinutes?: number | null;
  startLocal?: string | null;
  endLocal?: string | null;
}

/** 没有 `adjustment` 就是没被折算；有但原因列表为空，是后端推不出原因，不能当作没折算丢掉。 */
export function adjustmentReasons(adjustment: AdjustmentInput | null | undefined): number[] {
  if (!adjustment) return [];
  const reasons = adjustment.reasons ?? [];
  return reasons.length > 0 ? reasons : [ADJUSTMENT_REASON.Unexplained];
}

/** 原因文字只展示后端给的 `adjustment`，不在这里再推规则，也不含任何口径数值（与 MCP 同一份措辞）。
 *  `kindLabel` 见 `requestKindLabel`。 */
export function adjustmentText(
  adjustment: AdjustmentInput | null | undefined,
  effectiveMinutes: number | null | undefined,
  kindLabel: string,
  L: Translate,
  rawMinutes?: number | null,
): string | null {
  const reasons = adjustmentReasons(adjustment);
  if (reasons.length === 0 || !adjustment) return null;
  const units = { hour: L("App::UnitHour"), minute: L("App::UnitMinute") };
  const parts = reasons.map((reason) => {
    switch (reason) {
      case ADJUSTMENT_REASON.Rounding: {
        const { roundingMinutes, roundingMode } = adjustment;
        const modeKey = roundingMode === undefined ? undefined : ROUNDING_MODE_KEYS[roundingMode];
        return roundingMinutes && modeKey
          ? L("App::AdjustReasonRounding", roundingMinutes, L(modeKey))
          : L("App::AdjustReasonRoundingBare");
      }
      case ADJUSTMENT_REASON.Minimum:
        return adjustment.minimumMinutes
          ? L("App::AdjustReasonMinimum", kindLabel, formatMinutes(adjustment.minimumMinutes, units))
          : L("App::AdjustReasonMinimumBare", kindLabel);
      // 几张相连的请假算一次，补足的分钟记在整串最早那张上
      case ADJUSTMENT_REASON.ContiguousMinimum:
        return L(
          "App::AdjustReasonContiguousMinimum",
          kindLabel,
          formatMinutes(adjustment.minimumMinutes, units),
          formatMinutes(adjustment.chainMinutes, units),
          formatMinutes((effectiveMinutes ?? 0) - (rawMinutes ?? 0), units),
        );
      // 时刻只在后端取得到时才有；缺一个就整段不写，不拿半截时刻拼句。
      // 「按实际计入」只在零碎是唯一原因时才对，并存起步等原因时分钟可能被改
      case ADJUSTMENT_REASON.FragmentedTime: {
        const only = reasons.length === 1;
        if (adjustment.startLocal && adjustment.endLocal) {
          return L(
            only ? "App::AdjustReasonFragmentedTime" : "App::AdjustReasonFragmentedTimeWithOthers",
            adjustment.startLocal,
            adjustment.endLocal,
          );
        }
        return L(only ? "App::AdjustReasonFragmentedTimeBare" : "App::AdjustReasonFragmentedTimeBareWithOthers");
      }
      // 起步 1 天时这天整天计；否则是碰到的半天按那个半天的班段整段计
      case ADJUSTMENT_REASON.HalfDay:
        return L(adjustment.minimumHalfDays === 2 ? "App::AdjustReasonWholeDay" : "App::AdjustReasonHalfDay", kindLabel);
      case ADJUSTMENT_REASON.StatedChosen:
        return L("App::AdjustReasonStatedChosen");
      case ADJUSTMENT_REASON.OutsideShift:
        return L("App::AdjustReasonOutsideShift", formatMinutes(adjustment.outsideShiftMinutes ?? 0, units));
      case ADJUSTMENT_REASON.MinimumLimited:
        return L("App::AdjustReasonMinimumLimited", formatHours(effectiveMinutes, units.hour));
      case ADJUSTMENT_REASON.Unconfigured:
        return L("App::AdjustReasonUnconfigured");
      default:
        return L("App::AdjustReasonUnexplained");
    }
  });
  return parts.join(L("App::AdjustReasonSeparator"));
}

/** 悬停用的整句：系统按多少计、单据班内时长多少、为什么。 */
export function adjustmentNote(
  adjustment: AdjustmentInput | null | undefined,
  rawMinutes: number | null | undefined,
  effectiveMinutes: number | null | undefined,
  kindLabel: string,
  L: Translate,
): string | null {
  const text = adjustmentText(adjustment, effectiveMinutes, kindLabel, L, rawMinutes);
  if (text === null) return null;
  const hour = L("App::UnitHour");
  return L("App::AdjustNote", formatHours(effectiveMinutes, hour), formatHours(rawMinutes, hour), text);
}

export interface AdjustedRowInput {
  kind?: number;
  leaveType?: number;
  rawMinutes?: number | null;
  effectiveMinutes?: number | null;
  adjustment?: AdjustmentInput | null;
}

/** 被折算清单里一行的原因文字；相连合算的「补的分钟」要班内时长，所以整行传入。 */
export function adjustedRowReason(row: AdjustedRowInput, L: Translate): string | null {
  return adjustmentText(
    row.adjustment,
    row.effectiveMinutes,
    requestKindLabel(row.kind, row.leaveType, L),
    L,
    row.rawMinutes,
  );
}
