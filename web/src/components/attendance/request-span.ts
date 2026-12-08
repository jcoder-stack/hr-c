/** 申请的起止，精确到它自己的粒度：按小时的给时刻，按半天的给换算到班次上的时刻并附上下午作提示；
 *  那天没有班次、换算不出时刻的一端退回上下午，缺数据时退回日期，不替缺失的半天兜一个「上午」。
 *  只显示日期或上下午时，HR 看不出一个人是出去了半天还是一整天。 */
export interface RequestSpanInput {
  dateFrom?: string;
  dateTo?: string;
  granularity?: number;
  startLocal?: string | null;
  endLocal?: string | null;
  startPart?: number;
  endPart?: number;
  resolvedStartLocal?: string | null;
  resolvedEndLocal?: string | null;
}

export interface RequestSpanOptions {
  /** 跨年的列表要带年份，单月视图不带。 */
  withYear?: boolean;
}

const HOURLY = 0;
const HALF_DAY = 1;

const clock = (local: string) => local.slice(11, 16);

export function formatRequestSpan(
  input: RequestSpanInput,
  partLabel: (part: number) => string,
  options: RequestSpanOptions = {},
): string {
  const day = (iso: string | undefined) => (iso ? (options.withYear ? iso.slice(0, 10) : iso.slice(5, 10)) : "—");
  const { dateFrom, dateTo } = input;
  if (input.granularity === HOURLY && input.startLocal && input.endLocal) {
    const startDate = input.startLocal.slice(0, 10);
    const endDate = input.endLocal.slice(0, 10);
    return startDate === endDate
      ? `${day(startDate)} ${clock(input.startLocal)}–${clock(input.endLocal)}`
      : `${day(startDate)} ${clock(input.startLocal)} – ${day(endDate)} ${clock(input.endLocal)}`;
  }
  if (input.granularity === HALF_DAY && input.startPart !== undefined && input.endPart !== undefined) {
    const startPart = partLabel(input.startPart);
    const endPart = partLabel(input.endPart);
    const samePart = dateFrom === dateTo && input.startPart === input.endPart;
    const { resolvedStartLocal: start, resolvedEndLocal: end } = input;
    if (!start && !end) return samePart ? `${day(dateFrom)} ${startPart}` : `${day(dateFrom)} ${startPart} – ${day(dateTo)} ${endPart}`;
    const hint = samePart ? `（${startPart}）` : `（${startPart} – ${endPart}）`;
    if (start && end && start.slice(0, 10) === end.slice(0, 10)) return `${day(start)} ${clock(start)}–${clock(end)}${hint}`;
    const from = start ? `${day(start)} ${clock(start)}` : `${day(dateFrom)} ${startPart}`;
    const to = end ? `${day(end)} ${clock(end)}` : `${day(dateTo)} ${endPart}`;
    return `${from} – ${to}${hint}`;
  }
  return dateFrom === dateTo ? day(dateFrom) : `${day(dateFrom)} – ${day(dateTo)}`;
}

/** 多天的半天单在某一天实际覆盖的班上时段，只给时刻；单天的单起止已经说明白了，不重复。 */
export function formatRequestDayPart(input: RequestSpanInput & { dayStartLocal?: string | null; dayEndLocal?: string | null }): string | null {
  if (input.granularity !== HALF_DAY || input.dateFrom === input.dateTo) return null;
  if (!input.dayStartLocal || !input.dayEndLocal) return null;
  return `${clock(input.dayStartLocal)}–${clock(input.dayEndLocal)}`;
}
