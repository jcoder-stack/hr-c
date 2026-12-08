import type { JcStackAttendanceSettlementPeriodDto } from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";

/** 周期列表按起始日期倒序：端点不支持排序参数，客户端切片前先排好，
 *  否则「假分页」切出来的页面顺序会跟着后端返回顺序漂移。 */
export function sortPeriodsByDateFromDesc(
  items: JcStackAttendanceSettlementPeriodDto[],
): JcStackAttendanceSettlementPeriodDto[] {
  return [...items].sort((a, b) => (b.dateFrom ?? "").localeCompare(a.dateFrom ?? ""));
}

/** 照 src/api/models/jcStackAttendanceSettlementPeriodStatus.ts 的实际成员抄，
 *  对应关系见后端 JcStack.Attendance.Settlement.PeriodStatus：Open=0、Closed=1、Reopened=2。 */
export const PERIOD_STATUS_KEYS: Record<number, string> = {
  0: "App::PeriodStatus:Open",
  1: "App::PeriodStatus:Closed",
  2: "App::PeriodStatus:Reopened",
};

export const PERIOD_STATUS_TONE: Record<number, Status> = {
  0: "info",
  1: "neutral",
  2: "warning",
};

export const PERIOD_STATUS_CLOSED = 1;

/**
 * 登录后该落到哪个周期：**最近一个未封账、并且已经结束的周期**。
 *
 * 不是「包含今天的那一条」。九月中旬 HR 干的活是结八月，落到进行中的九月等于把她推到
 * 一个此刻做不了的周期上。也不是「起始日期最新的未封账周期」——派生逻辑会提前建出未来
 * 周期（开发库里 2026-10 已存在且状态是进行中），那条排在最前会更糟。
 *
 * 都没有时依次退到「已开始的未封账周期」与「任意未封账周期」，实在没有就让调用方去周期列表。
 */
export function pickWorkingPeriod(
  items: JcStackAttendanceSettlementPeriodDto[],
  today: string,
): JcStackAttendanceSettlementPeriodDto | undefined {
  const open = sortPeriodsByDateFromDesc(items).filter(
    (item) => item.status !== PERIOD_STATUS_CLOSED,
  );
  return (
    open.find((item) => (item.dateTo ?? "") < today) ??
    open.find((item) => (item.dateFrom ?? "") <= today) ??
    open[0]
  );
}

/** 首页的「当前周期」：优先取包含今天的那一条；今天落在周期之外（如两期之间的空档）时
 *  退到起始日期最新的一条，免得首页在换期当天空着。 */
export function pickCurrentPeriod(
  items: JcStackAttendanceSettlementPeriodDto[],
  today: string,
): JcStackAttendanceSettlementPeriodDto | undefined {
  const containing = items.find(
    (item) => (item.dateFrom ?? "") <= today && today <= (item.dateTo ?? ""),
  );
  return containing ?? sortPeriodsByDateFromDesc(items)[0];
}
