/** 后端 TimeSpan 序列化成 "HH:mm:ss"，而 time 输入框只认 "HH:mm"。 */
export function toTimeInput(value: string | null | undefined): string {
  if (!value) return "";
  const [hours, minutes] = value.split(":");
  return minutes === undefined ? value : `${hours}:${minutes}`;
}

/** 空串表示该可空字段不传；直接发 "" 给 TimeSpan 会被后端判为格式错误。 */
export function toTimeSpan(value: string): string | undefined {
  if (!value) return undefined;
  return value.length === 5 ? `${value}:00` : value;
}

/** 打卡窗口这类可以跨到次日的时刻：后端存成 TimeSpan，超过 24 小时序列化成 "d.HH:mm:ss"。
 *  `<input type="time">` 装不下 26 小时，所以拆成「时刻 + 次日」两个控件的值。 */
export function toDayTimeInput(value: string | null | undefined): { time: string; nextDay: boolean } {
  if (!value) return { time: "", nextDay: false };
  // 天数前缀只可能出现在第一个冒号之前；小数秒（"07:00:00.5"）里的点不是分隔符
  const dot = value.indexOf(".");
  const colon = value.indexOf(":");
  const nextDay = dot > 0 && (colon < 0 || dot < colon);
  const clock = nextDay ? value.slice(dot + 1) : value;
  const [hours, minutes] = clock.split(":");
  return { time: minutes === undefined ? clock : `${hours}:${minutes}`, nextDay };
}

/** 空时刻表示该字段不传；勾了次日就加上天数前缀，后端按 TimeSpan 解析成 24 小时以上。 */
export function toDayTimeSpan(time: string, nextDay: boolean): string | undefined {
  if (!time) return undefined;
  const clock = time.length === 5 ? `${time}:00` : time;
  return nextDay ? `1.${clock}` : clock;
}

/** DateOnly 序列化成 "yyyy-MM-dd"，与 date 输入框一致；只需处理空值与带时刻的情形。 */
export function toDateInput(value: string | null | undefined): string {
  if (!value) return "";
  return value.slice(0, 10);
}

/** 空串表示该可空日期不传，后端的 DateOnly? 收不了 ""。 */
export function toDateOnly(value: string): string | undefined {
  return value || undefined;
}

/** 「生效日 ~ 失效日」展示串；失效日为空即无限期，文案由调用方给（这层不碰 i18n）。 */
export function formatPeriod(
  from: string | null | undefined,
  to: string | null | undefined,
  openEndedLabel: string,
): string {
  return `${toDateInput(from) || "—"} ~ ${toDateInput(to) || openEndedLabel}`;
}

export const DAY_MS = 86_400_000;

/** 日期一律走字符串与 UTC 运算：本地时区的夏令时与偏移会把整周挪错一天。 */
export const toUtcMs = (iso: string) =>
  Date.UTC(Number(iso.slice(0, 4)), Number(iso.slice(5, 7)) - 1, Number(iso.slice(8, 10)));

export const toIsoDate = (ms: number) => new Date(ms).toISOString().slice(0, 10);

export const dayNumber = (iso: string) => Math.round(toUtcMs(iso) / DAY_MS);

export const addDays = (iso: string, days: number) => toIsoDate(toUtcMs(iso) + days * DAY_MS);

/** .NET DayOfWeek 编号：周日 0…周六 6，与后端同一套，两侧不做重排。 */
export const dayOfWeek = (iso: string) => new Date(toUtcMs(iso)).getUTCDay();

export function mondayOf(iso: string): string {
  return toIsoDate(toUtcMs(iso) - ((dayOfWeek(iso) + 6) % 7) * DAY_MS);
}

export const isMonday = (iso: string) => dayOfWeek(iso) === 1;

/** 当月一号，"YYYY-MM-DD" 纯字符串截断，不做日期运算——避免了任何时区换算的机会。 */
export function monthStartIso(today: string): string {
  return `${today.slice(0, 7)}-01`;
}

const pad2 = (n: number) => String(n).padStart(2, "0");

const wallClockFormatters = new Map<string, Intl.DateTimeFormat>();

/** 运行时 Intl 不认的时区名（精简 ICU）回落 UTC：与后端未配置时的口径一致，也不让页面白屏。 */
function wallClockFormatter(timeZone: string): Intl.DateTimeFormat {
  const cached = wallClockFormatters.get(timeZone);
  if (cached) return cached;
  let formatter: Intl.DateTimeFormat;
  try {
    // h23：部分引擎在 hour12: false 下把午夜写成 24
    formatter = new Intl.DateTimeFormat("en-US", {
      timeZone,
      hourCycle: "h23",
      year: "numeric",
      month: "numeric",
      day: "numeric",
      hour: "numeric",
      minute: "numeric",
      second: "numeric",
    });
  } catch (error) {
    if (!(error instanceof RangeError)) throw error;
    formatter = wallClockFormatter("UTC");
  }
  wallClockFormatters.set(timeZone, formatter);
  return formatter;
}

interface WallClock {
  year: number;
  month: number;
  day: number;
  hour: number;
  minute: number;
  second: number;
}

function wallClock(ms: number, timeZone: string): WallClock {
  const parts: Record<string, number> = {};
  for (const part of wallClockFormatter(timeZone).formatToParts(ms)) {
    if (part.type !== "literal") parts[part.type] = Number(part.value);
  }
  return {
    year: parts.year,
    month: parts.month,
    day: parts.day,
    hour: parts.hour,
    minute: parts.minute,
    second: parts.second,
  };
}

/** 只接 API 返回的真实时刻：不带时区后缀的也当 UTC，按运行时本地解析会让结果随机器变。 */
function parseInstant(value: string): number {
  return Date.parse(/(?:Z|[+-]\d{2}:?\d{2})$/i.test(value) ? value : `${value}Z`);
}

/** 真实时刻（`*Utc`、`creationTime` 等）按租户时区显示成 `yyyy-MM-dd HH:mm`。
 *  `*Local` 字段已是租户墙钟，按字符串截取，不走这里。 */
export function formatInstant(value: string | null | undefined, timeZone: string): string {
  if (!value) return "";
  const ms = parseInstant(value);
  if (Number.isNaN(ms)) return value;
  const w = wallClock(ms, timeZone);
  return `${w.year}-${pad2(w.month)}-${pad2(w.day)} ${pad2(w.hour)}:${pad2(w.minute)}`;
}

/** 「今天」按租户时区的日历取：运行时本地时区在 SSR（Node 进程）与浏览器里可能不同，
 *  首屏与客户端跳转会算出不同的今天。 */
export function todayIso(timeZone: string, now: Date = new Date()): string {
  const w = wallClock(now.getTime(), timeZone);
  return `${w.year}-${pad2(w.month)}-${pad2(w.day)}`;
}

/** 该时区某日 0 点对应的 UTC 毫秒。偏移随时刻变（夏令时），所以用猜出的时刻再取一次偏移校正。 */
export function zonedMidnightUtc(isoDate: string, timeZone: string): number {
  const wall = toUtcMs(isoDate);
  const offsetAt = (ms: number) => {
    const w = wallClock(ms, timeZone);
    return Date.UTC(w.year, w.month - 1, w.day, w.hour, w.minute, w.second) - ms;
  };
  const guess = wall - offsetAt(wall);
  const corrected = wall - offsetAt(guess);
  // 0 点被夏令时跳过时，校正结果会落回前一天 23 点；当天第一个存在的时刻就是跳变那一刻，即 guess
  return todayIso(timeZone, new Date(corrected)) === isoDate ? corrected : guess;
}

/** 分钟显示成带单位的时长。`h:mm` 会被读成时间点（「9:42」像到岗时刻而不是九小时四十二分），
 *  所以单位词条由调用方传入（这层不碰 i18n）；0 与空值收成破折号，否则月报里满屏的 `0` 会把
 *  真正非零的异常淹掉。 */
export function formatMinutes(
  minutes: number | null | undefined,
  units: { hour: string; minute: string },
): string {
  if (!minutes) return "—";
  const sign = minutes < 0 ? "-" : "";
  const abs = Math.abs(minutes);
  const hours = Math.floor(abs / 60);
  const rest = abs % 60;
  if (hours === 0) return `${sign}${rest} ${units.minute}`;
  if (rest === 0) return `${sign}${hours} ${units.hour}`;
  return `${sign}${hours} ${units.hour} ${rest} ${units.minute}`;
}

/** 请假、外出、出差的时长按小时带小数显示，与企微单据的「4.2 小时」同一写法：口径按 0.1 小时取整时
 *  分钟数正好落在 6 的倍数上，「4 小时 12 分」反而对不上企微。保留两位、不拖末尾的 0；0 与空值同样收成破折号。 */
export function formatHours(minutes: number | null | undefined, hourUnit: string): string {
  if (!minutes) return "—";
  const sign = minutes < 0 ? "-" : "";
  return `${sign}${Math.round((Math.abs(minutes) * 100) / 60) / 100} ${hourUnit}`;
}

/** 按小时小数显示的逐日指标：请假、外出、出差三类申请时长。 */
export const REQUEST_MINUTE_KEYS: ReadonlySet<string> = new Set([
  "App::DayLeaveMinutes",
  "App::DayOutingMinutes",
  "App::DayBusinessTripMinutes",
]);

/** 天数带小数（半天假记 0.5），整数不拖小数点。 */
export function formatDays(value: number | null | undefined): string {
  if (value === undefined || value === null) return "—";
  return String(Math.round(value * 100) / 100);
}

/** 周一起始的整周网格：`from` 所在周的周一到 `to` 所在周的周日，区间外补 `null`。 */
export function calendarWeeks(from: string, to: string): (string | null)[][] {
  const leading = (dayOfWeek(from) + 6) % 7;
  const trailing = (7 - dayOfWeek(to)) % 7;
  const start = addDays(from, -leading);
  const end = addDays(to, trailing);
  const weeks: (string | null)[][] = [];
  for (let cursor = start; cursor <= end; cursor = addDays(cursor, 7)) {
    const week: (string | null)[] = [];
    for (let i = 0; i < 7; i++) {
      const date = addDays(cursor, i);
      week.push(date >= from && date <= to ? date : null);
    }
    weeks.push(week);
  }
  return weeks;
}

/** 某月的首末日，喂给 `calendarWeeks` 即得该月的整周网格。 */
export function monthBounds(year: number, month0: number): [string, string] {
  const first = toIsoDate(Date.UTC(year, month0, 1));
  return [first, toIsoDate(Date.UTC(year, month0 + 1, 0))];
}
