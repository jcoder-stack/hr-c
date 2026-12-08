import type { QueryClient } from "@tanstack/react-query";
import { getGetApiAttendanceIssuesByEmployeeQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeCloseReadinessQueryKey } from "@/api/endpoints/period/period";
import {
  getGetApiAttendancePeriodsCodeWecomNoRecordsQueryKey,
  getGetApiAttendancePeriodsCodeWecomNoRecordsSummaryQueryKey,
} from "@/api/endpoints/we-com-no-record/we-com-no-record";
import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementWeComNoRecordState as NoRecordState,
} from "@/api/models";

/** 与后端 `WeComNoRecordState` 的整数值一致。 */
export const NO_RECORD_STATE = { Pending: 0, Confirmed: 1 } as const satisfies Record<string, NoRecordState>;

const monthDay = (date: string) => date.slice(5, 10);

/** 企微还没有恢复的段只写起点（`since` 给「11-04 起」的说法），不写终点：终点只是查到的最后一天。 */
export function spanText(from: string, to: string, ongoing: boolean, since: (date: string) => string): string {
  if (ongoing) return since(monthDay(from));
  return from === to ? monthDay(from) : `${monthDay(from)}～${monthDay(to)}`;
}

/** 时刻按字符串截取，不交给 `Date` 换算时区；跨零点归前一天的卡带 +1，与打卡视角同一写法。 */
export function unwrittenTimes(date: string, timesLocal: string[]): string {
  return timesLocal.map((at) => `${at.slice(11, 16)}${at.slice(0, 10) > date ? "+1" : ""}`).join("、");
}

/** 一个人一段日子里未写入系统的卡；没有写「—」。 */
export function unwrittenText(punches: { date: string; timeLocal: string }[]): string {
  if (punches.length === 0) return "—";
  const byDate = new Map<string, string[]>();
  for (const { date, timeLocal } of punches) byDate.set(date, [...(byDate.get(date) ?? []), timeLocal]);
  return [...byDate].map(([date, times]) => `${monthDay(date)} ${unwrittenTimes(date, times)}`).join("；");
}

/** 日历提示条要说的段：同一段的每一天都带着同一份起止，只说一次。 */
export function noRecordSpans(days: DayDto[]): { from: string; to: string; ongoing: boolean }[] {
  const spans = new Map<string, { from: string; to: string; ongoing: boolean }>();
  for (const { weComNoRecord: span } of days) {
    if (span?.from) spans.set(span.from, { from: span.from, to: span.to ?? span.from, ongoing: span.ongoing ?? false });
  }
  return [...spans.values()];
}

/** 没有企微无记录的人时，工作台与待办清单上什么都不出现。 */
export function worklistNoRecordVisible(people: number | undefined): boolean {
  return (people ?? 0) > 0;
}

/** 确认、撤销、重算、封账与重开之后，专页名单、工作台人数、待办清单的标签与封账提醒都跟着变。 */
export function invalidateNoRecords(queryClient: QueryClient, code: string) {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeWecomNoRecordsQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeWecomNoRecordsSummaryQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeCloseReadinessQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceIssuesByEmployeeQueryKey() }),
  ]);
}
