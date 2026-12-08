import type { Locale } from "date-fns";
import { format } from "date-fns";

/** 年下拉里列出的年份跨度：当年往前 10 年、往后 1 年。
 *
 * 这是**界面可选范围**，不是业务参数：它不参与任何判定，只决定下拉里能翻到哪一年。
 * 补登离职日期、补一条上个季度的纠正都要往回翻几十个月，逐月点太慢。 */
const YEARS_BACK = 10;
const YEARS_AHEAD = 1;

export interface CalendarBounds {
  startMonth: Date;
  endMonth: Date;
}

export function calendarBounds(today: Date): CalendarBounds {
  const year = today.getFullYear();
  return {
    startMonth: new Date(year - YEARS_BACK, 0, 1),
    endMonth: new Date(year + YEARS_AHEAD, 11, 1),
  };
}

/** 模块加载时算一次：日历每渲染重算会让 `startMonth`/`endMonth` 每次都是新引用，
 * react-day-picker 据此重置当前显示的月份。跨年那天重开页面即更新。 */
export const CALENDAR_BOUNDS = calendarBounds(new Date());

/** 年月下拉里的月份名。
 *
 * shadcn 的 Calendar 默认用 `toLocaleString("default", …)` 格式化月份下拉，走的是运行时 locale
 * 而不是日历自己的 `locale`，于是中文界面里会冒出 Jan…Dec。日期格子与标题都跟 `locale` 走，
 * 只有这一个下拉不跟，看着像漏翻译。传进去的 formatters 会覆盖它那一份默认实现。
 *
 * 按 locale 缓存：每渲染新建一个对象会让 react-day-picker 每次都拿到新的 formatters 引用。 */
const monthFormatters = new Map<Locale | undefined, { formatMonthDropdown: (date: Date) => string }>();

export function calendarFormatters(locale: Locale | undefined) {
  let cached = monthFormatters.get(locale);
  if (!cached) {
    cached = { formatMonthDropdown: (date: Date) => format(date, "LLL", { locale }) };
    monthFormatters.set(locale, cached);
  }
  return cached;
}
