import { useLocalization } from "@jcoder-stack/abp-react/react";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { FormCard } from "@/components/form/form-card";
import { cn } from "@/lib/utils";
import type { ShiftFormValues } from "@/routes/_layout/_authed/shifts/-shift-form";
import {
  clockMinutes,
  formatMinutes,
  type Range,
  shiftTimeline,
  shiftWorkFromValues,
} from "@/routes/_layout/_authed/shifts/-shift-overview";
import { ShiftTimelineView } from "@/routes/_layout/_authed/shifts/-shift-timeline";

type Localize = ReturnType<typeof useLocalization>;

export const SHIFT_TYPE_KEYS: Record<string, string> = {
  "0": "App::ShiftType:Fixed",
  "1": "App::ShiftType:Flexible",
  "2": "App::ShiftType:Free",
};

export function durationText(L: Localize, minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return L("App::ShiftView:Minutes", rest);
  return rest === 0 ? L("App::ShiftView:Hours", hours) : L("App::ShiftView:HoursMinutes", hours, rest);
}

interface Digest {
  key: string;
  label: string;
  value: string;
  hint: string;
  off?: boolean;
}

/**
 * 查看态：先一条时间轴把一天怎么上画出来，再用「规则一览」把上下班、工时、午休、容忍、加班、窗口各说成一句。
 * 没配或不适用的项是灰字，免得 HR 把「未填写」读成一条规则。
 */
export function ShiftOverview(props: { values: ShiftFormValues }) {
  const L = useLocalization();
  const v = props.values;
  const nextDay = L("App::NextDay");
  const range = ([a, b]: Range) => `${formatMinutes(a, nextDay)} ~ ${formatMinutes(b, nextDay)}`;
  const timeline = shiftTimeline(v);
  const work = shiftWorkFromValues(v);
  const free = v.type === "2";
  const segments = timeline?.segments ?? [];
  const lunch = timeline?.lunch ?? null;
  const breaks = timeline?.breaks ?? [];
  const window = timeline?.window ?? null;
  const overtime = clockMinutes(v.overtimeStartTime, v.overtimeStartTimeNextDay);

  const times: Digest = free
    ? {
        key: "times",
        label: L("App::ShiftView:Times"),
        value: L("App::ShiftView:FreeTimes"),
        hint: L("App::ShiftView:FreeTimesHint"),
      }
    : v.type === "1"
      ? {
          key: "times",
          label: L("App::ShiftView:Times"),
          value: timeline?.flex ? L("App::ShiftView:ArriveBetween", range(timeline.flex.arrive)) : "",
          hint: L(
            "App::ShiftView:FlexHint",
            Number.isNaN(v.workDurationMinutes) ? "?" : durationText(L, v.workDurationMinutes),
            timeline?.flex?.stay ? formatMinutes(timeline.flex.stay[1], nextDay) : "?",
            v.requiredPunchCount || "?",
          ),
        }
      : {
          key: "times",
          label: L("App::ShiftView:Times"),
          value: segments.map(range).join(L("App::ShiftView:Comma")),
          hint:
            L("App::ShiftView:SegmentCount", segments.length, segments.length * 2) +
            (segments.some(([, end]) => end > 1440) ? L("App::ShiftView:CrossesMidnight") : ""),
        };

  const digest: Digest[] = [
    times,
    free || !work
      ? {
          key: "work",
          label: L("App::ShiftView:Work"),
          value: L("App::ShiftView:FreeWork"),
          hint: L("App::ShiftView:FreeWorkHint"),
          off: true,
        }
      : {
          key: "work",
          label: L("App::ShiftView:Work"),
          value: L("App::ShiftView:Net", durationText(L, work.net)),
          hint:
            work.net === work.span
              ? L("App::ShiftView:SpanNoRest", durationText(L, work.span))
              : L("App::ShiftView:SpanRest", durationText(L, work.span), work.span - work.net),
        },
  ];
  if (!free) {
    digest.push(
      lunch
        ? {
            key: "lunch",
            label: L("App::ShiftView:Lunch"),
            value: range(lunch),
            hint: L("App::ShiftView:LunchHint", lunch[1] - lunch[0]),
          }
        : {
            key: "lunch",
            label: L("App::ShiftView:Lunch"),
            value: L("App::ShiftView:LunchOff"),
            hint: L(
              segments.length > 1
                ? "App::ShiftView:LunchBetween"
                : breaks.length > 0
                  ? "App::ShiftView:LunchOnlyBreaks"
                  : "App::ShiftView:LunchNone",
            ),
            off: true,
          },
    );
  }
  if (breaks.length > 0)
    digest.push({
      key: "breaks",
      label: L("App::ShiftView:Breaks"),
      value: breaks.map(range).join(L("App::ShiftView:Comma")),
      hint: L(
        "App::ShiftView:BreaksHint",
        breaks.reduce((sum, [start, end]) => sum + end - start, 0),
      ),
    });
  const tolerance = (minutes: number) =>
    minutes === 0 ? L("App::ShiftView:NoTolerance") : L("App::ShiftView:Tolerance", minutes);
  digest.push(
    free
      ? {
          key: "tolerance",
          label: L("App::ShiftView:LateEarly"),
          value: L("App::ShiftView:NotJudged"),
          hint: L("App::ShiftView:NotJudgedHint"),
          off: true,
        }
      : {
          key: "tolerance",
          label: L("App::ShiftView:LateEarly"),
          value: `${tolerance(v.lateToleranceMinutes)} / ${tolerance(v.earlyLeaveToleranceMinutes)}`,
          hint: L(
            v.lateToleranceMinutes === 0 && v.earlyLeaveToleranceMinutes === 0
              ? "App::ShiftView:NoToleranceHint"
              : "App::ShiftView:ToleranceHint",
          ),
        },
    overtime !== null
      ? {
          key: "overtime",
          label: L("App::ShiftView:Overtime"),
          value: L("App::ShiftView:OvertimeFrom", formatMinutes(overtime, nextDay)),
          hint: L("App::ShiftView:OvertimeHint"),
        }
      : {
          key: "overtime",
          label: L("App::ShiftView:Overtime"),
          value: L("App::ShiftView:OvertimeOff"),
          hint: L("App::ShiftView:OvertimeOffHint"),
          off: true,
        },
    window
      ? {
          key: "window",
          label: L("App::PunchWindow"),
          value: range(window),
          hint: L("App::ShiftView:WindowHint", durationText(L, window[1] - window[0])),
        }
      : {
          key: "window",
          label: L("App::PunchWindow"),
          value: L(free ? "App::ShiftView:WindowNatural" : "App::ShiftView:WindowDefault"),
          hint: L(free ? "App::ShiftView:WindowNaturalHint" : "App::ShiftView:WindowDefaultHint"),
          off: true,
        },
  );

  return (
    <>
      <div className="flex flex-wrap items-center gap-2">
        <StatusBadge status={v.type === "0" ? "neutral" : "info"}>{L(SHIFT_TYPE_KEYS[v.type] ?? "")}</StatusBadge>
        {work && !free && (
          <StatusBadge status="neutral">
            {L("App::ShiftView:NetSpan", durationText(L, work.net), durationText(L, work.span))}
          </StatusBadge>
        )}
      </div>

      <FormCard
        title={L("App::ShiftView:Day")}
        description={L(free ? "App::ShiftView:DayHintFree" : "App::ShiftView:DayHint")}
      >
        {timeline && <ShiftTimelineView timeline={timeline} />}
        {segments.length > 0 && (
          <div className="-mx-4 -mb-4 overflow-x-auto rounded-b-lg border-t">
            <table className="w-full text-sm">
              <thead>
                <tr className="border-b bg-muted/50 text-left text-xs text-muted-foreground">
                  <th className="px-4 py-2 font-normal">{L("App::Segments")}</th>
                  <th className="px-4 py-2 font-normal">{L("App::ShiftView:ClockIn")}</th>
                  <th className="px-4 py-2 font-normal">{L("App::ShiftView:ClockOut")}</th>
                  <th className="px-4 py-2 font-normal">{L("App::ShiftView:Length")}</th>
                </tr>
              </thead>
              <tbody className="tabular-nums">
                {segments.map(([start, end], index) => (
                  // 段的位置就是它的身份
                  <tr key={`segment-${index}`} className="border-b last:border-b-0">
                    <td className="px-4 py-2">{L("App::ShiftView:SegmentNo", index + 1)}</td>
                    <td className="px-4 py-2">{formatMinutes(start, nextDay)}</td>
                    <td className="px-4 py-2">{formatMinutes(end, nextDay)}</td>
                    <td className="px-4 py-2">{durationText(L, end - start)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            {work && work.net === work.span && (
              <p className="border-t bg-status-warning/10 px-4 py-2 text-sm text-status-warning">
                {L("App::ShiftView:NoRestWarning")}
              </p>
            )}
          </div>
        )}
      </FormCard>

      <FormCard title={L("App::GroupView:Digest")} description={L("App::ShiftView:DigestHint")}>
        {/* 格子各画右、下边框，外圈多出的那一像素由负边距藏进 overflow-hidden；条目数凑不满一行时空位仍是卡片底色 */}
        <div className="-mx-4 -mb-4 overflow-hidden rounded-b-lg border-t">
          <div className="-mr-px -mb-px grid sm:grid-cols-2 lg:grid-cols-3">
            {digest.map((item) => (
              <div key={item.key} className="space-y-1 border-r border-b p-4">
                <div className="text-xs text-muted-foreground">{item.label}</div>
                <div
                  className={cn("text-base font-medium tabular-nums", item.off && "font-normal text-muted-foreground")}
                >
                  {item.value}
                </div>
                <div className="text-sm text-muted-foreground">{item.hint}</div>
              </div>
            ))}
          </div>
        </div>
      </FormCard>

      {free && (
        <FormCard title={L("App::ShiftView:FreeNoteTitle")}>
          <p className="text-sm text-muted-foreground">
            {L("App::ShiftView:FreeNote", v.lateToleranceMinutes, v.earlyLeaveToleranceMinutes)}
          </p>
        </FormCard>
      )}
    </>
  );
}
