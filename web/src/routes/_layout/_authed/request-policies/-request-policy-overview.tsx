import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useState } from "react";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { FormCard } from "@/components/form/form-card";
import { Input } from "@/components/ui/input";
import { cn } from "@/lib/utils";
import {
  type RequestPolicyFormValues,
  REQUEST_KIND_KEYS,
  ROUNDING_MODE_KEYS,
} from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import {
  applyHourPolicy,
  isByDay,
  isUnrounded,
  policyTrial,
  SAMPLE_HALF_DAY,
} from "@/routes/_layout/_authed/request-policies/-request-policy-trial";
import { durationText } from "@/routes/_layout/_authed/shifts/-shift-overview-view";

type Localize = ReturnType<typeof useLocalization>;

/** 「向上」「四舍五入」「向下」；句子里接在步长后面。 */
function direction(L: Localize, mode: string): string {
  return L(ROUNDING_MODE_KEYS[Number(mode)] ?? "");
}

/** 把一条口径说成 HR 会说的一句话。 */
function leadSentence(L: Localize, v: RequestPolicyFormValues): string {
  const comma = L("App::ShiftView:Comma");
  const calendar = v.kind === "0" && v.durationBasis === "1";
  if (isByDay(v)) {
    const day = {
      "0": "App::PolicyView:LeadDayNone",
      "1": "App::PolicyView:LeadDayHalf",
      "2": "App::PolicyView:LeadDayWhole",
    }[v.minimumHalfDays];
    const parts = [
      L(day ?? "App::PolicyView:LeadDayNone"),
      L(calendar ? "App::PolicyView:LeadRestCounted" : "App::PolicyView:LeadRestSkipped"),
    ];
    return L("App::PolicyView:Sentence", L("App::PolicyView:ByDay"), parts.join(comma));
  }
  const parts: string[] = [];
  if (v.minimumMinutes > 0) parts.push(L("App::PolicyView:LeadMinimum", durationText(L, v.minimumMinutes)));
  if (isUnrounded(v)) {
    parts.push(L(v.minimumMinutes > 0 ? "App::PolicyView:LeadActualRest" : "App::PolicyView:LeadActual"));
  } else {
    parts.push(L("App::PolicyView:LeadRound", v.roundingMinutes, direction(L, v.roundingMode)));
  }
  parts.push(L(v.deductLunch ? "App::PolicyView:LeadLunch" : "App::PolicyView:LeadNoLunch"));
  if (v.kind === "0" && v.countOutsideShift) parts.push(L("App::PolicyView:LeadOutside"));
  if (calendar) parts.push(L("App::PolicyView:LeadRestCounted"));
  return L("App::PolicyView:Sentence", L("App::PolicyView:ByHour"), parts.join(comma));
}

/** 几档典型单据各计多少：条形里浅色是单据本身，暖色是起步或取整多计的部分。查看态与编辑预览共用。 */
export function PolicyTrialCard(props: { values: RequestPolicyFormValues }) {
  const L = useLocalization();
  const v = props.values;
  const byDay = isByDay(v);
  const rows = policyTrial(v);
  const scale = byDay ? SAMPLE_HALF_DAY * 2 : Math.max(...rows.map((r) => Math.max(r.raw, r.counted)));
  const pct = (m: number) => `${Math.min(100, (m / scale) * 100)}%`;
  const reason = (r: (typeof rows)[number]) =>
    r.reason === "rounding"
      ? L("App::PolicyView:Reason:rounding", v.roundingMinutes, direction(L, v.roundingMode))
      : L(`App::PolicyView:Reason:${r.reason}`);
  const caseText = (r: (typeof rows)[number]) =>
    byDay ? L(`App::PolicyView:Case:${r.case}`) : durationText(L, r.raw);

  return (
    <FormCard
      title={L("App::PolicyView:Trial")}
      description={L(byDay ? "App::PolicyView:TrialHintDays" : "App::PolicyView:TrialHintHours")}
    >
      <div className="-mx-4 -mb-4 border-t">
        <div className="grid grid-cols-[minmax(0,1.1fr)_minmax(0,1fr)] gap-x-4 bg-muted/50 px-4 py-1.5 text-xs text-muted-foreground sm:grid-cols-[minmax(0,1.1fr)_minmax(0,1fr)_minmax(0,1.6fr)]">
          <span>{L("App::PolicyView:Asked")}</span>
          <span>{L("App::PolicyView:Counted")}</span>
          <span className="hidden sm:block">{L("App::PolicyView:Why")}</span>
        </div>
        {rows.map((r) => (
          <div
            key={r.case}
            className="grid grid-cols-[minmax(0,1.1fr)_minmax(0,1fr)] items-center gap-x-4 gap-y-1 border-t px-4 py-2.5 text-sm tabular-nums sm:grid-cols-[minmax(0,1.1fr)_minmax(0,1fr)_minmax(0,1.6fr)]"
          >
            <div className="min-w-0 space-y-1">
              <div>{caseText(r)}</div>
              <div className="relative h-2 overflow-hidden rounded-full bg-muted">
                <i className="absolute inset-y-0 left-0 bg-status-info/40" style={{ width: pct(Math.min(r.raw, r.counted)) }} />
                {r.counted > r.raw && (
                  <i
                    className="absolute inset-y-0 bg-status-warning/50"
                    style={{ left: pct(r.raw), width: pct(r.counted - r.raw) }}
                  />
                )}
              </div>
            </div>
            <div className="font-medium">
              {r.counted === 0 ? "0" : durationText(L, r.counted)}
              {r.counted !== r.raw && (
                <span
                  className={cn(
                    "ml-1.5 rounded px-1.5 text-xs font-normal",
                    r.counted > r.raw ? "bg-status-warning/15 text-status-warning" : "bg-status-info/15 text-status-info",
                  )}
                >
                  {r.counted > r.raw ? "+" : "−"}
                  {durationText(L, Math.abs(r.counted - r.raw))}
                </span>
              )}
            </div>
            <div className="col-span-2 text-xs text-muted-foreground sm:col-span-1">{reason(r)}</div>
          </div>
        ))}
        {!byDay && <TryIt values={v} />}
      </div>
    </FormCard>
  );
}

function TryIt(props: { values: RequestPolicyFormValues }) {
  const L = useLocalization();
  const [hours, setHours] = useState(1);
  const [minutes, setMinutes] = useState(10);
  const raw = hours * 60 + minutes;
  const counted = applyHourPolicy(props.values, raw);
  const num = (value: string) => Math.max(0, Number.parseInt(value, 10) || 0);
  return (
    <div className="flex flex-wrap items-center gap-2 border-t bg-muted/50 px-4 py-2.5 text-sm">
      <span>{L("App::PolicyView:Try")}</span>
      <Input
        type="number"
        min={0}
        aria-label={L("App::PolicyView:TryHours")}
        className="h-8 w-16 text-right tabular-nums"
        value={hours}
        onChange={(e) => setHours(num(e.target.value))}
      />
      {L("App::PolicyView:TryHours")}
      <Input
        type="number"
        min={0}
        max={59}
        aria-label={L("App::PolicyView:TryMinutes")}
        className="h-8 w-16 text-right tabular-nums"
        value={minutes}
        onChange={(e) => setMinutes(num(e.target.value))}
      />
      {L("App::PolicyView:TryMinutes")}
      <span className="text-muted-foreground">→</span>
      <b className="font-medium tabular-nums">
        {L("App::PolicyView:TryResult", counted === 0 ? "0" : durationText(L, counted))}
      </b>
    </div>
  );
}

interface Digest {
  key: string;
  label: string;
  value: string;
  hint: string;
  off?: boolean;
}

/** 查看态：一句话说清怎么计，再试算，再把每个参数各说一句；没开的项是灰字。 */
export function RequestPolicyOverview(props: { values: RequestPolicyFormValues }) {
  const L = useLocalization();
  const v = props.values;
  const leave = v.kind === "0";
  const byDay = isByDay(v);
  const calendar = leave && v.durationBasis === "1";

  const digest: Digest[] = [];
  if (leave) {
    digest.push({
      key: "unit",
      label: L("App::PolicyView:Unit"),
      value: L(byDay ? "App::PolicyEdit:ByDay" : "App::PolicyEdit:ByHour"),
      hint: L("App::PolicyView:UnitHint"),
    });
  }
  if (byDay) {
    const hint = { "1": "App::PolicyView:DayHalfHint", "2": "App::PolicyView:DayWholeHint" }[v.minimumHalfDays];
    digest.push({
      key: "minimum",
      label: L("App::PolicyView:Minimum"),
      value: L(`App::DayMinimum:${{ "1": "Half", "2": "Whole" }[v.minimumHalfDays] ?? "None"}`),
      hint: L(hint ?? "App::PolicyView:DayNoneHint"),
      off: hint === undefined,
    });
  } else {
    digest.push(
      v.minimumMinutes > 0
        ? {
            key: "minimum",
            label: L("App::PolicyView:Minimum"),
            value: durationText(L, v.minimumMinutes),
            hint: L("App::PolicyView:MinimumHint"),
          }
        : {
            key: "minimum",
            label: L("App::PolicyView:Minimum"),
            value: L("App::PolicyView:NoMinimum"),
            hint: L("App::PolicyView:NoMinimumHint"),
            off: true,
          },
      isUnrounded(v)
        ? {
            key: "rounding",
            label: L("App::PolicyView:Rounding"),
            value: L("App::PolicyView:NoRounding"),
            hint: L("App::PolicyView:NoRoundingHint"),
            off: true,
          }
        : {
            key: "rounding",
            label: L("App::PolicyView:Rounding"),
            value: L("App::PolicyView:RoundingValue", v.roundingMinutes, direction(L, v.roundingMode)),
            hint: L("App::PolicyView:RoundingHint"),
          },
    );
  }
  digest.push({
    key: "lunch",
    label: L("App::PolicyView:Lunch"),
    value: L(v.deductLunch ? "App::PolicyView:LunchOn" : "App::PolicyView:LunchOff"),
    hint: L(v.deductLunch ? "App::PolicyView:LunchOnHint" : "App::PolicyView:LunchOffHint"),
    off: !v.deductLunch,
  });
  if (leave && !byDay) {
    digest.push({
      key: "outside",
      label: L("App::PolicyView:Outside"),
      value: L(v.countOutsideShift ? "App::PolicyView:OutsideOn" : "App::PolicyView:OutsideOff"),
      hint: L(v.countOutsideShift ? "App::PolicyView:OutsideOnHint" : "App::PolicyView:OutsideOffHint"),
      off: !v.countOutsideShift,
    });
  }
  if (leave) {
    digest.push({
      key: "rest",
      label: L("App::PolicyView:RestDay"),
      value: L(calendar ? "App::PolicyView:RestCounted" : "App::PolicyView:RestSkipped"),
      hint: L(calendar ? "App::PolicyView:RestCountedHint" : "App::PolicyView:RestSkippedHint"),
      off: !calendar,
    });
  }

  return (
    <>
      <div className="flex flex-wrap items-center gap-2">
        <StatusBadge status="info">{L(REQUEST_KIND_KEYS[Number(v.kind)] ?? "")}</StatusBadge>
        {leave && (
          <StatusBadge status="neutral">{L(byDay ? "App::PolicyEdit:ByDay" : "App::PolicyEdit:ByHour")}</StatusBadge>
        )}
        {calendar && <StatusBadge status="neutral">{L("App::PolicyView:RestBadge")}</StatusBadge>}
      </div>

      <FormCard title={L("App::PolicyView:How")}>
        <p className="text-base leading-relaxed">{leadSentence(L, v)}</p>
      </FormCard>

      <PolicyTrialCard values={v} />

      <FormCard title={L("App::GroupView:Digest")} description={L("App::PolicyView:DigestHint")}>
        {/* 同班次的规则一览：格子各画右、下边框，外圈多出的一像素由负边距藏进 overflow-hidden */}
        <div className="-mx-4 -mb-4 overflow-hidden rounded-b-lg border-t">
          <div className="-mr-px -mb-px grid sm:grid-cols-2 lg:grid-cols-3">
            {digest.map((item) => (
              <div key={item.key} className="space-y-1 border-r border-b p-4">
                <div className="text-xs text-muted-foreground">{item.label}</div>
                <div className={cn("text-base font-medium", item.off && "font-normal text-muted-foreground")}>
                  {item.value}
                </div>
                <div className="text-sm text-muted-foreground">{item.hint}</div>
              </div>
            ))}
          </div>
        </div>
      </FormCard>
    </>
  );
}
