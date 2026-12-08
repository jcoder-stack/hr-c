import { useLocalization } from "@jcoder-stack/abp-react/react";
import { cn } from "@/lib/utils";
import { formatMinutes, type Range, type ShiftTimeline } from "@/routes/_layout/_authed/shifts/-shift-overview";

const SEGMENT = "bg-status-info/20 text-status-info";
const LUNCH = "bg-[repeating-linear-gradient(135deg,var(--color-border)_0_4px,transparent_4px_8px)]";
// 班内休息只有几像素宽，斜纹看不出来，画成色块上的缺口
const BREAK = "border border-status-info/50 bg-card";

/** 色块里的文字要压在午休斜纹之上，否则午休从中间切过时读不出起止。 */
function BandLabel(props: { text: string }) {
  return <span className="relative z-10 rounded bg-card px-1">{props.text}</span>;
}

/** 一天的时间轴：打卡窗口是虚线框，打卡段是色块，午休是斜纹，班内休息是缺口，加班起算是一条虚竖线。 */
export function ShiftTimelineView(props: { timeline: ShiftTimeline }) {
  const L = useLocalization();
  const t = props.timeline;
  const nextDay = L("App::NextDay");
  const span = t.hi - t.lo;
  const left = (m: number) => `${((m - t.lo) / span) * 100}%`;
  const width = ([a, b]: Range) => `${((b - a) / span) * 100}%`;
  const range = ([a, b]: Range) => `${formatMinutes(a, nextDay)} ~ ${formatMinutes(b, nextDay)}`;
  // 色块占横轴四分之一以上才在里面写起止，窄的只靠悬停与下面的段表
  const roomy = ([a, b]: Range) => (b - a) / span >= 0.25;
  const tick = (m: number) =>
    m === 1440 ? L("App::ShiftView:NextDayZero") : String(Math.floor((m >= 1440 ? m - 1440 : m) / 60)).padStart(2, "0");

  const band =
    "absolute top-5 flex h-8 items-center justify-center overflow-hidden whitespace-nowrap rounded text-xs tabular-nums";
  return (
    <div className="space-y-2">
      <div className="relative h-20" role="img" aria-label={t.segments.map(range).join(L("App::ListSeparator"))}>
        {t.window && (
          <div
            className="absolute top-3.5 h-11 rounded border border-dashed bg-muted/50"
            style={{ left: left(t.window[0]), width: width(t.window) }}
            title={`${L("App::PunchWindow")} ${range(t.window)}`}
          />
        )}
        {t.segments.map((segment, index) => (
          <div
            // 段的位置就是它的身份
            key={`segment-${index}`}
            className={cn(band, SEGMENT)}
            style={{ left: left(segment[0]), width: width(segment) }}
            title={`${L("App::ShiftView:SegmentNo", index + 1)} ${range(segment)}`}
          >
            {roomy(segment) && <BandLabel text={`${formatMinutes(segment[0])} ~ ${formatMinutes(segment[1])}`} />}
          </div>
        ))}
        {t.flex && (
          <>
            <div
              className={cn(band, "border border-status-info/40 bg-status-info/10 text-status-info")}
              style={{
                left: left(t.flex.arrive[0]),
                width: width(t.flex.arrive),
              }}
              title={range(t.flex.arrive)}
            >
              {L("App::ShiftView:Arrive")}
            </div>
            {t.flex.stay && (
              <div
                className={cn(band, SEGMENT, "opacity-70")}
                style={{
                  left: left(t.flex.stay[0]),
                  width: width(t.flex.stay),
                }}
              >
                <BandLabel text={L("App::ShiftView:LeaveBy", formatMinutes(t.flex.stay[1], nextDay))} />
              </div>
            )}
          </>
        )}
        {t.free && (
          <div
            className={cn(band, "border border-status-info/40 bg-status-info/10 text-status-info")}
            style={{ left: left(t.free[0]), width: width(t.free) }}
          >
            {L("App::ShiftView:FreeBand")}
          </div>
        )}
        {t.lunch && (
          <div
            className={cn("absolute top-5 z-0 h-8 rounded-sm", LUNCH)}
            style={{ left: left(t.lunch[0]), width: width(t.lunch) }}
            title={`${L("App::ShiftView:Lunch")} ${range(t.lunch)}`}
          />
        )}
        {t.breaks.map((rest, index) => (
          <div
            // 休息段的位置就是它的身份
            key={`break-${index}`}
            className={cn("absolute top-5 z-0 h-8", BREAK)}
            style={{ left: left(rest[0]), width: width(rest) }}
            title={`${L("App::ShiftView:Breaks")} ${range(rest)}`}
          />
        ))}
        {t.midnight && (
          <div className="absolute top-2 bottom-5 border-l border-muted-foreground/40" style={{ left: left(1440) }} />
        )}
        {t.overtime !== null && (
          <div
            className="absolute top-1 bottom-5 border-l-2 border-dashed border-status-warning"
            style={{ left: left(t.overtime) }}
          >
            <span className="absolute -top-1 left-1 whitespace-nowrap text-xs text-status-warning">
              {L("App::ShiftView:OvertimeFrom", formatMinutes(t.overtime, nextDay))}
            </span>
          </div>
        )}
        {t.ticks.map((m) => (
          <span
            key={m}
            className="absolute bottom-0 -translate-x-1/2 whitespace-nowrap text-xs text-muted-foreground tabular-nums"
            style={{ left: left(m) }}
          >
            {tick(m)}
          </span>
        ))}
      </div>

      <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground">
        {t.segments.length > 0 && <Legend swatch={SEGMENT} label={L("App::Segments")} />}
        {t.flex && (
          <Legend swatch="border border-status-info/40 bg-status-info/10" label={L("App::ShiftView:Arrive")} />
        )}
        {t.lunch && <Legend swatch={LUNCH} label={L("App::ShiftView:Lunch")} />}
        {t.breaks.length > 0 && <Legend swatch={BREAK} label={L("App::ShiftView:Breaks")} />}
        {t.window && (
          <Legend swatch="border border-dashed border-muted-foreground bg-muted/50" label={L("App::PunchWindow")} />
        )}
        {t.overtime !== null && <Legend swatch="w-0.5 bg-status-warning" label={L("App::OvertimeStartTime")} />}
      </div>
    </div>
  );
}

function Legend(props: { swatch: string; label: string }) {
  return (
    <span className="inline-flex items-center gap-1.5">
      <i aria-hidden className={cn("inline-block h-2.5 w-3.5 rounded-sm", props.swatch)} />
      {props.label}
    </span>
  );
}
