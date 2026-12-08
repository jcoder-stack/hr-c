import type { JcStackAttendancePolicyNextYearCalendarStatusDto } from "@/api/models";

/** 后端枚举按数字序列化，生成的常量只有 `NUMBER_n`，这里给成员起回名字。 */
const ARRANGEMENT_COMPLETE = 3;

const NOT_FILLED_REASON_KEYS: Record<number, string> = {
  1: "App::NextYearCalendar:Reason:AutoFillOff",
  2: "App::NextYearCalendar:Reason:DefaultCodeTaken",
  3: "App::NextYearCalendar:Reason:OtherRegion",
};

export interface NextYearCalendarNotice {
  messageKey: string;
  /** 目标年已开始仍未就绪是事故前夜，升为警示；窗口前段只是提醒。 */
  level: "info" | "warning";
  args: string[];
  /** 「已发布但没自动填入」的原因词条，本地化后作为正文的第二个参数。 */
  reasonKey?: string;
}

/** 下一年默认日历未就绪时给 HR 的提示；窗口外或已就绪返回 null。
 *
 *  判定顺序：失败优先于「未发布」——只失败过的年份后端报的是 NotFetched，状态本身分不出失败；
 *  安排已完整时旧的失败原因不再相关，按「没填入」的原因说。 */
export function nextYearCalendarNotice(
  status: JcStackAttendancePolicyNextYearCalendarStatusDto | undefined,
): NextYearCalendarNotice | null {
  if (!status || status.inWindow !== true || status.calendarReady === true) return null;

  const year = String(status.year ?? "");
  const level = status.yearStarted === true ? "warning" : "info";
  const complete = status.arrangementState === ARRANGEMENT_COMPLETE;

  if (!complete && status.lastError) {
    // 原因是异常原文，自带句点，文案后面还有「。」
    const reason = status.lastError.replace(/[.。]\s*$/, "");
    return { messageKey: "App::NextYearCalendar:FetchFailed", level, args: [year, reason] };
  }
  if (!complete) {
    return { messageKey: "App::NextYearCalendar:Pending", level, args: [year] };
  }
  const reasonKey = NOT_FILLED_REASON_KEYS[status.notFilledReason ?? 0];
  if (reasonKey) {
    return { messageKey: "App::NextYearCalendar:NotFilled", level, args: [year], reasonKey };
  }
  return { messageKey: "App::NextYearCalendar:NotYetFilled", level, args: [year] };
}
