import {
  type ShiftFormValues,
  shiftWorkSpan,
  toDayTimeSpan,
  toTimeSpan,
} from "@/routes/_layout/_authed/shifts/-shift-form";

/** 一天之内的分钟数；次日的时刻加 1440，与后端超过 24 小时的 TimeSpan 同一口径。 */
export type Range = readonly [number, number];

export function clockMinutes(time: string, nextDay = false): number | null {
  const match = /^(\d{1,2}):(\d{2})/.exec(time);
  if (!match) return null;
  return Number(match[1]) * 60 + Number(match[2]) + (nextDay ? 1440 : 0);
}

function range(start: number | null, end: number | null): Range | null {
  return start !== null && end !== null && end > start ? [start, end] : null;
}

type TimelineInput = Pick<
  ShiftFormValues,
  | "type"
  | "segments"
  | "restBreaks"
  | "flexInStart"
  | "flexInEnd"
  | "workDurationMinutes"
  | "lunchStart"
  | "lunchEnd"
  | "overtimeStartTime"
  | "overtimeStartTimeNextDay"
  | "punchWindowStart"
  | "punchWindowEnd"
  | "punchWindowEndNextDay"
>;

export interface ShiftTimeline {
  /** 横轴起止，取整到两小时。 */
  lo: number;
  hi: number;
  ticks: number[];
  window: Range | null;
  segments: Range[];
  lunch: Range | null;
  breaks: Range[];
  /** 弹性班：到岗区间，以及最晚到岗时干满净工时加午休的那段在岗时间。 */
  flex: { arrive: Range; stay: Range | null } | null;
  /** 自由打卡：一整天（或打卡窗口）都可以打卡。 */
  free: Range | null;
  overtime: number | null;
  /** 横轴跨过零点，要画分界线并把刻度标成「次日」。 */
  midnight: boolean;
}

/**
 * 查看态与编辑预览共用的一天时间轴：横轴盖住打卡窗口、班段与加班起算时刻。
 * 没填齐的段不画；一样都画不出来时返回 null。
 */
export function shiftTimeline(values: TimelineInput): ShiftTimeline | null {
  const window = range(
    clockMinutes(values.punchWindowStart),
    clockMinutes(values.punchWindowEnd, values.punchWindowEndNextDay),
  );
  const lunch = values.type === "2" ? null : range(clockMinutes(values.lunchStart), clockMinutes(values.lunchEnd));
  const ranges = (list: ShiftFormValues["segments"]) =>
    values.type === "0"
      ? list
          .map((s) => range(clockMinutes(s.start, s.startNextDay), clockMinutes(s.end, s.endNextDay)))
          .filter((r): r is Range => r !== null)
      : [];
  const segments = ranges(values.segments);
  const breaks = ranges(values.restBreaks);

  let flex: ShiftTimeline["flex"] = null;
  if (values.type === "1") {
    const arrive = range(clockMinutes(values.flexInStart), clockMinutes(values.flexInEnd));
    if (arrive) {
      const rest = lunch ? lunch[1] - lunch[0] : 0;
      const stay = Number.isNaN(values.workDurationMinutes)
        ? null
        : range(arrive[1], arrive[1] + values.workDurationMinutes + rest);
      flex = { arrive, stay };
    }
  }
  const free = values.type === "2" ? (window ?? [0, 1440]) : null;
  const overtime = clockMinutes(values.overtimeStartTime, values.overtimeStartTimeNextDay);

  const points = [
    ...(window ?? []),
    ...segments.flat(),
    ...(lunch ?? []),
    ...breaks.flat(),
    ...(flex ? [...flex.arrive, ...(flex.stay ?? [])] : []),
    ...(free ?? []),
    ...(overtime === null ? [] : [overtime]),
  ];
  if (segments.length === 0 && !flex && !free) return null;

  const lo = Math.floor(Math.min(...points) / 120) * 120;
  const hi = Math.max(lo + 120, Math.ceil(Math.max(...points) / 120) * 120);
  const step = hi - lo > 1200 ? 240 : 120;
  const ticks: number[] = [];
  for (let m = lo; m <= hi; m += step) ticks.push(m);
  return {
    lo,
    hi,
    ticks,
    window,
    segments,
    lunch,
    breaks,
    flex,
    free,
    overtime,
    midnight: lo < 1440 && hi > 1440,
  };
}

/** 净工时与在岗跨度，口径同列表那一列（`shiftWorkSpan`），只是从表单值算。 */
export function shiftWorkFromValues(values: TimelineInput): { net: number; span: number } | null {
  return shiftWorkSpan({
    type: Number(values.type) as 0 | 1 | 2,
    segments: values.segments.map((s, index) => ({
      index,
      start: toDayTimeSpan(s.start, s.startNextDay) ?? "",
      end: toDayTimeSpan(s.end, s.endNextDay) ?? "",
    })),
    workDurationMinutes: Number.isNaN(values.workDurationMinutes) ? null : values.workDurationMinutes,
    lunchStart: toTimeSpan(values.lunchStart),
    lunchEnd: toTimeSpan(values.lunchEnd),
    restBreaks: values.restBreaks.map((b) => ({
      start: toDayTimeSpan(b.start, b.startNextDay),
      end: toDayTimeSpan(b.end, b.endNextDay),
    })),
  });
}

const pad = (n: number) => String(n).padStart(2, "0");

/** 「次日 02:00」；不带前缀的写法用在时间轴色块里，那里零点分界线已经说明了次日。 */
export function formatMinutes(minutes: number, nextDayLabel?: string): string {
  const clock = `${pad(Math.floor((minutes % 1440) / 60))}:${pad(minutes % 60)}`;
  return minutes >= 1440 && nextDayLabel ? `${nextDayLabel} ${clock}` : clock;
}
