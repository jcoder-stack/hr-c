import type { JcStackAttendanceSettlementLeaveComparisonDto as LeaveComparisonDto } from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";

/** 与后端 `LeaveComparisonTab` 的整数值一致。 */
export const COMPARISON_TAB = { SingleDay: 0, CrossDay: 1 } as const;
/** 与后端 `LeaveComparisonStatus` 的整数值一致。 */
export const COMPARISON_STATUS = { Pending: 0, Decided: 1 } as const;
/** 与后端 `LeaveDurationSide` 的整数值一致。 */
export const DURATION_SIDE = { System: 0, Stated: 1 } as const;

export type ComparisonState = "pending" | "stale" | "stated" | "system";

/** 一张单的确认状态：选过但企微之后改了时长的，后端已按待确认算，这里单独标出来，HR 才知道为什么又回到待确认。 */
export function comparisonState(item: LeaveComparisonDto): ComparisonState {
  if (item.status === COMPARISON_STATUS.Decided && item.decision) {
    return item.decision.side === DURATION_SIDE.Stated ? "stated" : "system";
  }
  return item.staleStatedText ? "stale" : "pending";
}

export const COMPARISON_STATE_KEYS: Record<ComparisonState, string> = {
  pending: "App::LeaveComparison:Pending",
  stale: "App::LeaveComparison:Stale",
  stated: "App::LeaveComparison:ChoseStated",
  system: "App::LeaveComparison:ChoseSystem",
};

export const COMPARISON_STATE_TONE: Record<ComparisonState, Status> = {
  pending: "warning",
  stale: "warning",
  stated: "success",
  system: "success",
};

/** 企微减系统的分钟，带正负号：正数是企微记得多。 */
export function signedMinutes(minutes: number | undefined, format: (m: number) => string): string {
  if (!minutes) return format(0);
  return `${minutes > 0 ? "+" : "−"}${format(Math.abs(minutes))}`;
}

type Translate = (key: string, ...args: unknown[]) => string;

/** 系统核算的依据，一段一句：班次、单据落在班内的时段、班外不计与扣掉的分钟，再接申请口径的原因。
 *  口径原因由调用方按 `adjustmentText` 给出，这里不重复推规则。 */
export function basisParts(
  item: LeaveComparisonDto,
  L: Translate,
  format: (minutes: number) => string,
  adjustment: string | null,
): string[] {
  const basis = item.basis;
  if (!basis) return [];
  const parts = [
    L(
      basis.shiftShifted ? "App::LeaveComparison:BasisShiftShifted" : "App::LeaveComparison:BasisShift",
      basis.shiftStartLocal,
      basis.shiftEndLocal,
    ),
    basis.inShiftStartLocal
      ? L("App::LeaveComparison:BasisInShift", basis.inShiftStartLocal, basis.inShiftEndLocal)
      : L("App::LeaveComparison:BasisNotInShift"),
  ];
  // 口径开了「班外照单据计入」时班前班后的分钟已计入，否则不计
  const counted = basis.outsideShiftCounted;
  if (basis.beforeShiftMinutes)
    parts.push(L(counted ? "App::LeaveComparison:BasisBeforeCounted" : "App::LeaveComparison:BasisBefore", format(basis.beforeShiftMinutes)));
  if (basis.afterShiftMinutes)
    parts.push(L(counted ? "App::LeaveComparison:BasisAfterCounted" : "App::LeaveComparison:BasisAfter", format(basis.afterShiftMinutes)));
  if (basis.deductedMinutes) parts.push(L("App::LeaveComparison:BasisDeducted", format(basis.deductedMinutes)));
  parts.push(L("App::LeaveComparison:BasisInShiftMinutes", format(basis.inShiftMinutes ?? 0)));
  if (adjustment) parts.push(adjustment);
  return parts;
}
