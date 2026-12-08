import type { Localize } from "@jcoder-stack/abp-react/react";
import type {
  JcStackAttendanceCorrectionConfirmSkipReason as SkipReason,
  JcStackAttendanceCorrectionCorrectionDto as CorrectionDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import {
  activeCorrections,
  CORRECTION_KIND,
  CORRECTION_STATUS,
  type DayReviewState,
  dayReviewState,
  MIN_CORRECTION_REASON_LENGTH,
} from "@/components/attendance/corrections";
import { formatInstant } from "@/components/attendance/time";

/** 照 src/api/models/jcStackAttendanceCorrectionConfirmSkipReason.ts 抄：
 *  0 没有异常、1 已纠正、2 已确认、3 不在周期内。 */
export const CONFIRM_SKIP_REASON_KEYS: Record<SkipReason, string> = {
  0: "App::ConfirmSkip:NoIssue",
  1: "App::ConfirmSkip:Corrected",
  2: "App::ConfirmSkip:Confirmed",
  3: "App::ConfirmSkip:OutsidePeriod",
  4: "App::ConfirmSkip:ShiftMismatch",
};

/** 照 src/api/models/jcStackAttendanceCorrectionRevokeConfirmSkipReason.ts 抄：0 没有确认、1 不在周期内。 */
const REVOKE_CONFIRM_SKIP_REASON_KEYS: Record<number, string> = {
  0: "App::RevokeConfirmSkip:NotConfirmed",
  1: "App::ConfirmSkip:OutsidePeriod",
};

export function revokeConfirmSkipKey(reason: number | undefined): string | null {
  return reason === undefined ? null : (REVOKE_CONFIRM_SKIP_REASON_KEYS[reason] ?? null);
}

/** 预览不看理由，但后端入参要求非空；用一个占位值避免敲理由时反复预览。 */
export const CONFIRM_PREVIEW_REASON = "-";

/** 单天「确认无误」只给有异常且还没人看过的天。 */
export function canConfirmDay(day: DayDto): boolean {
  return (day.issueFlags ?? 0) !== 0 && dayReviewState(day) === "none";
}

/** 这个周期里有生效的确认才给「撤销本周期全部确认」；同天另有纠正也算，批量撤销只动确认。 */
export function canRevokeConfirmations(days: DayDto[]): boolean {
  return days.some((day) =>
    activeCorrections(day).some((item) => item.kind === CORRECTION_KIND.Confirm),
  );
}

/** 待复核 = 有异常标志且既没纠正也没确认。 */
export function pendingReviewCount(days: DayDto[]): number {
  return days.filter(canConfirmDay).length;
}

/** 理由够长且预览里确有可确认的日子才放行；后端仍会再校验一遍。 */
export function canSubmitConfirm(reason: string, confirmableCount: number): boolean {
  return reason.trim().length >= MIN_CORRECTION_REASON_LENGTH && confirmableCount > 0;
}

/** 核算异常行的复核种类（`ReviewKind`：0 无、1 已纠正、2 已确认）映射成日视图用的三态。 */
export function issueReviewState(reviewKind: number | undefined): DayReviewState {
  if (reviewKind === 1) return "corrected";
  if (reviewKind === 2) return "confirmed";
  return "none";
}

/** 进度格的数字：确认天数已含在已复核里，只作为附注，不重复累加。 */
export function reviewProgressParts(
  reviewed: number | undefined,
  confirmed: number | undefined,
  total: number | undefined,
) {
  const done = reviewed ?? 0;
  const all = total ?? 0;
  return { reviewed: done, total: all, confirmed: confirmed ?? 0, done: all > 0 && done >= all };
}

/** 判定变了由系统作废的确认没有作废人；人工作废的一律走原有显示。 */
export function systemRevokeReason(correction: CorrectionDto): string | null {
  if (
    correction.kind !== CORRECTION_KIND.Confirm ||
    correction.status !== CORRECTION_STATUS.Revoked ||
    correction.revokedBy ||
    !correction.revokedReason
  ) {
    return null;
  }
  return correction.revokedReason;
}

/** 作废对话框的说明：确认走「数字不变」的提示，其余沿用纠正内容。 */
export function revokeDescription(correction: CorrectionDto, L: Localize): string | undefined {
  const notice = revokeNotice(correction.kind);
  return notice ? L(notice) : (correction.detail ?? undefined);
}

/** 作废确认的对话框要先讲清「数字不变」，免得 HR 以为作废会改月报。 */
export function revokeNotice(kind: number | undefined): string | undefined {
  return kind === CORRECTION_KIND.Confirm ? "App::CorrectionRevokeConfirmNotice" : undefined;
}

/** 撤销预览每天的附注：「确认人 · 确认日期」。确认人的用户被删后后端给空名，写「不详」而不是留空；
 *  日期取租户时区的日历日，与页面其他时刻一致。 */
export function revokeConfirmNote(
  confirmedByName: string | null | undefined,
  confirmedAtUtc: string | null | undefined,
  timeZone: string,
  unknownLabel: string,
): string {
  const who = confirmedByName?.trim() || unknownLabel;
  const date = formatInstant(confirmedAtUtc, timeZone).slice(0, 10);
  return date ? `${who} · ${date}` : who;
}
