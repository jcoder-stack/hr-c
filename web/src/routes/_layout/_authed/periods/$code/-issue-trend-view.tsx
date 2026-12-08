import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import { ChevronDown, ChevronRight } from "lucide-react";
import { Fragment, useEffect, useMemo, useRef, useState } from "react";
import { useGetApiAttendancePeriodsCodeIssueTrend } from "@/api/endpoints/issue-trend/issue-trend";
import type {
  JcStackAttendanceSettlementIssueTrendDto,
  JcStackAttendanceSettlementIssueTrendFactDto,
  JcStackAttendanceSettlementIssueTrendSilentDto,
} from "@/api/models";
import { Instant } from "@/components/attendance/tenant-time-zone";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";
import {
  type ClusterRow,
  type ClusterSort,
  cellKey,
  clusters,
  datesOf,
  dayDistribution,
  FACT_KIND,
  isoDate,
  lateBins,
  matching,
  minutesOf,
  orderFacts,
  peopleCount,
  repeats,
  reportDate,
  selectedMask,
  showReportColumn,
  TREND_TYPES,
  type TrendRow,
  type TrendTypeKey,
  toggleType,
  weekday,
  weeksOf,
} from "@/routes/_layout/_authed/periods/$code/-issue-trend";

const TYPE_FILL: Record<TrendTypeKey, string> = {
  absent: "var(--series-4)",
  missing: "var(--series-3)",
  late: "var(--series-1)",
  early: "var(--series-2)",
  shift: "var(--series-muted)",
};

/** 露几行只是版面条数，不是「多少算集中、几次算反复」的门槛。 */
const CLUSTER_ROWS = 5;
const REPEAT_ROWS = 8;

/** 每天一格的最小宽度：容器更宽就铺满，更窄就横向滚动。 */
const MIN_STEP = 30;
const LEFT = 40;
const TOP = 26;
const PLOT = 240;
const BOTTOM = 48;

type Fact = JcStackAttendanceSettlementIssueTrendFactDto;
type Silent = JcStackAttendanceSettlementIssueTrendSilentDto;

interface Model {
  from: string;
  to: string;
  through: string;
  asOf: string | null;
  rows: TrendRow[];
  scheduled: Map<string, number>;
  facts: Map<string, Fact[]>;
  calendar: Map<string, { isWorkday: boolean; name: string }[]>;
  silent: Silent[];
  previous: JcStackAttendanceSettlementIssueTrendDto["previous"];
  groups: Map<string, string>;
  shifts: Map<string, string>;
  people: Map<string, { name: string; department: string }>;
}

function push<T>(map: Map<string, T[]>, key: string, value: T) {
  const list = map.get(key);
  if (list) list.push(value);
  else map.set(key, [value]);
}

function toModel(data: JcStackAttendanceSettlementIssueTrendDto): Model {
  const asOf = data.asOf ? isoDate(data.asOf) : null;
  const facts = new Map<string, Fact[]>();
  for (const f of data.facts ?? []) {
    const type = TREND_TYPES.find((t) => t.type === f.type);
    if (type) push(facts, `${cellKey(isoDate(f.date), f.attendanceGroupId ?? null, f.shiftId ?? null)}|${type.key}`, f);
  }
  const calendar: Model["calendar"] = new Map();
  for (const c of data.calendar ?? []) push(calendar, isoDate(c.date), { isWorkday: c.isWorkday ?? false, name: c.name ?? "" });
  return {
    from: isoDate(data.dateFrom),
    to: isoDate(data.dateTo),
    through: asOf ?? isoDate(data.dateTo),
    asOf,
    rows: (data.rows ?? []).map((r) => ({
      employeeId: r.employeeId ?? "",
      date: isoDate(r.date),
      groupId: r.attendanceGroupId ?? null,
      shiftId: r.shiftId ?? null,
      flags: r.flags ?? 0,
      lateMinutes: r.lateMinutes ?? 0,
      earlyMinutes: r.earlyLeaveMinutes ?? 0,
      absentMinutes: r.absentMinutes ?? 0,
    })),
    scheduled: new Map(
      (data.scheduled ?? []).map((s) => [cellKey(isoDate(s.date), s.attendanceGroupId ?? null, s.shiftId ?? null), s.employees ?? 0]),
    ),
    facts,
    calendar,
    silent: data.silent ?? [],
    previous: data.previous,
    groups: new Map((data.groups ?? []).map((g) => [g.id ?? "", g.name ?? ""])),
    shifts: new Map((data.shifts ?? []).map((s) => [s.id ?? "", s.name ?? ""])),
    people: new Map((data.employees ?? []).map((e) => [e.id ?? "", { name: e.name ?? "", department: e.departmentName ?? "" }])),
  };
}

function usePlaceName(model: Model) {
  const L = useLocalization();
  return (groupId: string | null, shiftId: string | null) => {
    const group = groupId == null ? L("App::IssueTrendNoGroup") : (model.groups.get(groupId) ?? "—");
    const shift = shiftId == null ? null : model.shifts.get(shiftId);
    return shift ? `${group} · ${shift}` : group;
  };
}

function useDayName() {
  const L = useLocalization();
  return (date: string) => `${date.slice(5)} ${L(`App::IssueTrendWeekdayLong:${weekday(date)}`)}`;
}

function Swatch(props: { type: TrendTypeKey; off?: boolean; className?: string }) {
  return (
    <span
      aria-hidden
      className={cn("inline-block size-2.5 shrink-0 rounded-sm", props.className)}
      style={{ background: props.off ? "var(--border)" : TYPE_FILL[props.type] }}
    />
  );
}

function PersonLink(props: { code: string; employeeId: string; model: Model; className?: string }) {
  const person = props.model.people.get(props.employeeId);
  return (
    <EmployeePeriodLink code={props.code} employeeId={props.employeeId} name={person?.name} className={props.className}>
      {person?.name || "—"}
    </EmployeePeriodLink>
  );
}

export function IssueTrendView(props: { code: string }) {
  const L = useLocalization();
  const query = useGetApiAttendancePeriodsCodeIssueTrend(props.code);
  const [selected, setSelected] = useState<TrendTypeKey[]>(TREND_TYPES.map((t) => t.key));
  const [day, setDay] = useState<string | null>(null);

  const data = query.data;
  const model = useMemo(() => (data ? toModel(data) : null), [data]);

  if (query.isError) return <FormErrorSummary errors={[L("Crud:OperationFailed")]} />;
  if (!model) return <Skeleton className="h-72 rounded-xl" />;
  if (model.rows.length === 0)
    return (
      <p className="rounded-xl border border-border bg-card p-4 text-sm text-muted-foreground">
        {L("App::IssueTrendEmpty")} {model.asOf ? L("App::IssueTrendAsOf", model.asOf) : null}
      </p>
    );

  return (
    <div className="space-y-4">
      {/* 外壳顶栏 h-14 是 sticky 的，图例要让出这一截 */}
      <div className="sticky top-14 z-10 flex flex-wrap items-center gap-2 bg-background py-2">
        {TREND_TYPES.map((t) => {
          const on = selected.includes(t.key);
          return (
            <button
              key={t.key}
              type="button"
              aria-pressed={on}
              onClick={() => setSelected((cur) => toggleType(cur, t.key))}
              className={cn(
                "inline-flex items-center gap-2 rounded-full border border-border px-2.5 py-1 text-sm sm:px-3.5 sm:py-1.5 sm:text-base",
                on ? "bg-accent text-foreground" : "text-muted-foreground",
              )}
            >
              <Swatch type={t.key} off={!on} className="size-3.5" />
              {L(t.label)}
              <span className="tabular-nums">{L("App::IssueTrendPeople", peopleCount(model.rows, t.bits))}</span>
            </button>
          );
        })}
        <span className="text-xs text-muted-foreground">
          {L("App::IssueTrendLegendNote")}
          {model.asOf ? ` ${L("App::IssueTrendAsOf", model.asOf)}` : null}
        </span>
      </div>

      <Figures model={model} selected={selected} />
      <DayChart model={model} selected={selected} day={day} onPick={(d) => setDay((cur) => (cur === d ? null : d))} />
      <Clusters code={props.code} model={model} selected={selected} day={day} onClear={() => setDay(null)} />
      <PeopleTabs code={props.code} model={model} selected={selected} />
    </div>
  );
}

function Figure(props: { title: string; value: string; note: string }) {
  return (
    <div className="rounded-xl border border-border bg-card px-4 py-3">
      <p className="text-xs text-muted-foreground">{props.title}</p>
      <p className="text-xl font-semibold tabular-nums">{props.value}</p>
      <p className="text-xs text-muted-foreground">{props.note}</p>
    </div>
  );
}

function Figures(props: { model: Model; selected: TrendTypeKey[] }) {
  const L = useLocalization();
  const { model, selected } = props;
  const mask = selectedMask(selected);
  const people = (key: TrendTypeKey) => peopleCount(model.rows, TREND_TYPES.find((t) => t.key === key)?.bits ?? 0);
  const minutes = (key: TrendTypeKey) => model.rows.reduce((sum, r) => sum + minutesOf(r, key), 0);
  const previous: Partial<Record<TrendTypeKey, number>> = {
    absent: model.previous?.absent,
    missing: model.previous?.missingPunch,
    late: model.previous?.late,
    early: model.previous?.earlyLeave,
    shift: model.previous?.shiftMismatch,
  };
  return (
    <div className="grid grid-cols-[repeat(auto-fit,minmax(9rem,1fr))] gap-3">
      <Figure
        title={L("App::IssueTrendFigureAny")}
        value={L("App::IssueTrendPeople", peopleCount(model.rows, mask))}
        note={L("App::IssueTrendFigureAnyNote", matching(model.rows, mask).length)}
      />
      {selected.includes("absent") ? (
        <Figure
          title={L("App::IssueFlag:Absent")}
          value={L("App::IssueTrendPeople", people("absent"))}
          note={L("App::IssueTrendFigureAbsentNote", Math.round(minutes("absent") / 6) / 10)}
        />
      ) : null}
      {selected.includes("late") ? (
        <Figure
          title={L("App::IssueFlag:Late")}
          value={L("App::IssueTrendPeople", people("late"))}
          note={L("App::IssueTrendFigureMinutesNote", minutes("late"))}
        />
      ) : null}
      <div className="rounded-xl border border-border bg-card px-4 py-3 text-xs text-muted-foreground">
        <p>
          {model.previous
            ? L("App::IssueTrendFigurePrevious", isoDate(model.previous.dateFrom).slice(5), isoDate(model.previous.dateTo).slice(5))
            : L("App::IssueTrendFigurePreviousNone")}
        </p>
        <ul className="mt-1 grid gap-x-3 gap-y-0.5 sm:grid-cols-2">
          {TREND_TYPES.filter((t) => selected.includes(t.key)).map((t) => (
            <li key={t.key} className="flex items-center gap-1.5 tabular-nums">
              <Swatch type={t.key} />
              {L(t.label)} {L("App::IssueTrendPeople", people(t.key))}（{model.previous ? (previous[t.key] ?? 0) : "—"}）
            </li>
          ))}
        </ul>
      </div>
    </div>
  );
}

function niceMax(value: number): number {
  if (value <= 4) return 4;
  const step = value <= 20 ? 4 : value <= 100 ? 20 : value <= 500 ? 50 : 100;
  return Math.ceil(value / step) * step;
}

function DayChart(props: { model: Model; selected: TrendTypeKey[]; day: string | null; onPick: (date: string) => void }) {
  const L = useLocalization();
  const dayName = useDayName();
  const { model, selected } = props;
  const mask = selectedMask(selected);
  const types = TREND_TYPES.filter((t) => selected.includes(t.key));
  const days = useMemo(() => {
    const byDate = new Map<string, TrendRow[]>();
    for (const r of model.rows) push(byDate, r.date, r);
    return datesOf(model.from, model.to).map((date) => ({ date, rows: byDate.get(date) ?? [] }));
  }, [model]);

  const scroller = useRef<HTMLDivElement>(null);
  const [available, setAvailable] = useState(0);
  useEffect(() => {
    const element = scroller.current;
    if (!element) return;
    const observer = new ResizeObserver(([entry]) => setAvailable(entry.contentRect.width));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const max = niceMax(Math.max(0, ...days.map((d) => types.reduce((sum, t) => sum + peopleCount(d.rows, t.bits), 0))));
  const y = (v: number) => TOP + PLOT - (v / max) * PLOT;
  const step = Math.max(MIN_STEP, (available - LEFT - 8) / days.length);
  const barWidth = Math.min(40, step * 0.66);
  const width = LEFT + days.length * step + 8;
  const height = TOP + PLOT + BOTTOM;

  return (
    <section className="space-y-2 rounded-xl border border-border bg-card p-4">
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
        <h3 className="text-sm font-medium">{L("App::IssueTrendChart")}</h3>
        <span className="text-xs text-muted-foreground">{L("App::IssueTrendChartNote")}</span>
      </div>
      <div ref={scroller} className="overflow-x-auto">
        <svg className="block" width={width} height={height} viewBox={`0 0 ${width} ${height}`} role="group" aria-label={L("App::IssueTrendChart")}>
          {[0, 0.5, 1].map((f) => (
            <g key={f}>
              <line x1={LEFT} x2={width - 4} y1={y(max * f)} y2={y(max * f)} stroke="var(--border)" />
              <text x={LEFT - 6} y={y(max * f) + 4} textAnchor="end" fontSize={13} fill="var(--muted-foreground)">
                {max * f}
              </text>
            </g>
          ))}
          {days.map(({ date, rows }, i) => {
            const x = LEFT + i * step;
            const bar = x + (step - barWidth) / 2;
            const active = date === props.day;
            const entries = model.calendar.get(date) ?? [];
            const holiday = entries.some((e) => !e.isWorkday);
            const makeup = entries.some((e) => e.isWorkday);
            const weekend = weekday(date) === 0 || weekday(date) === 6;
            const people = peopleCount(rows, mask);
            const label = makeup
              ? L("App::IssueTrendMakeupShort")
              : holiday
                ? L("App::IssueTrendHolidayShort")
                : L(`App::IssueTrendWeekday:${weekday(date)}`);
            const summary = [
              `${dayName(date)} ${L("App::IssueTrendPeople", people)}`,
              ...types.map((t) => `${L(t.label)} ${peopleCount(rows, t.bits)}`),
              ...new Set(entries.map((e) => `${L(e.isWorkday ? "App::IssueTrendMakeup" : "App::IssueTrendHoliday")} ${e.name}`)),
            ];
            let acc = 0;
            return (
              // SVG 里没有 button，用 role 让读屏与键盘也能选中这天
              <g
                key={date}
                role="button"
                tabIndex={0}
                aria-pressed={active}
                aria-label={summary.join("，")}
                className="group cursor-pointer outline-none"
                onClick={() => props.onPick(date)}
                onKeyDown={(e) => {
                  if (e.key !== "Enter" && e.key !== " ") return;
                  e.preventDefault();
                  props.onPick(date);
                }}
              >
                <title>{summary.join("\n")}</title>
                <rect
                  x={x + 1}
                  y={2}
                  width={step - 2}
                  height={height - 6}
                  rx={5}
                  fill={(weekend || holiday) && !makeup ? "var(--muted)" : "transparent"}
                  className={cn("group-focus-visible:stroke-ring", active ? "stroke-primary" : "stroke-transparent")}
                />
                {types.map((t) => {
                  const v = peopleCount(rows, t.bits);
                  if (!v) return null;
                  const top = y(acc + v);
                  const h = y(acc) - top;
                  acc += v;
                  return <rect key={t.key} x={bar} y={top} width={barWidth} height={h} fill={TYPE_FILL[t.key]} />;
                })}
                {people > 0 ? (
                  <text x={x + step / 2} y={y(acc) - 5} textAnchor="middle" fontSize={12} fill="var(--foreground)">
                    {people}
                  </text>
                ) : null}
                <text x={x + step / 2} y={TOP + PLOT + 19} textAnchor="middle" fontSize={13} fontWeight={active ? 700 : 400} fill={active ? "var(--foreground)" : "var(--muted-foreground)"}>
                  {Number(date.slice(8))}
                </text>
                <text x={x + step / 2} y={TOP + PLOT + 36} textAnchor="middle" fontSize={12} fill={makeup ? "var(--status-warning)" : "var(--muted-foreground)"}>
                  {label}
                </text>
              </g>
            );
          })}
        </svg>
      </div>
    </section>
  );
}

function useFactText() {
  const L = useLocalization();
  const slot = (p: { segmentIndex?: number; isCheckOut?: boolean }) =>
    L(p.isCheckOut ? "App::IssueTrendSlotOut" : "App::IssueTrendSlotIn", (p.segmentIndex ?? 0) + 1);
  return (fact: Fact): string => {
    switch (fact.kind) {
      case FACT_KIND.MissingPunches:
        return L("App::IssueTrendFact:MissingPunches", fact.count ?? 0, (fact.missingPunches ?? []).map(slot).join(L("App::IssueTrendSlotSeparator")));
      case FACT_KIND.StatutoryRestNotInCalendar:
        return L("App::IssueTrendFact:StatutoryRestNotInCalendar");
      case FACT_KIND.MakeupWorkday:
        return L("App::IssueTrendFact:MakeupWorkday", fact.name ?? "");
      case FACT_KIND.CalendarHoliday:
        return L("App::IssueTrendFact:CalendarHoliday", fact.name ?? "");
      case FACT_KIND.GroupRulesEffective:
        return L("App::IssueTrendFact:GroupRulesEffective");
      case FACT_KIND.ShiftRulesEffective:
        return L("App::IssueTrendFact:ShiftRulesEffective", fact.name ?? "");
      case FACT_KIND.PunchCount:
        return L("App::IssueTrendFact:PunchCount", fact.punchCount ?? 0, fact.usualPunchCount ?? 0);
      case FACT_KIND.EmployeeOverride:
        return L("App::IssueTrendFact:EmployeeOverride", fact.count ?? 0);
      case FACT_KIND.GroupOverride:
        return L("App::IssueTrendFact:GroupOverride", fact.count ?? 0);
      case FACT_KIND.MatchedByDefault:
        return L("App::IssueTrendFact:MatchedByDefault", fact.count ?? 0);
      case FACT_KIND.NoRequest:
        return L("App::IssueTrendFact:NoRequest");
      case FACT_KIND.HasRequest:
        return L("App::IssueTrendFact:HasRequest", fact.count ?? 0);
      case FACT_KIND.PendingRequest:
        return L("App::IssueTrendFact:PendingRequest", fact.count ?? 0);
      case FACT_KIND.WeComNoRecord:
        return L("App::IssueTrendFact:WeComNoRecord", fact.count ?? 0);
      default:
        return "";
    }
  };
}

function Clusters(props: { code: string; model: Model; selected: TrendTypeKey[]; day: string | null; onClear: () => void }) {
  const L = useLocalization();
  const dayName = useDayName();
  const { model, selected, day } = props;
  const placeName = usePlaceName(model);
  const factText = useFactText();
  const [sort, setSort] = useState<ClusterSort>("people");
  const [expandedAll, setExpandedAll] = useState(false);
  const [open, setOpen] = useState<string | null>(null);

  const all = useMemo(() => clusters(model.rows, model.scheduled, selected, sort), [model, selected, sort]);
  const rows = day ? all.filter((c) => c.date === day) : all;
  const shown = expandedAll ? rows : rows.slice(0, CLUSTER_ROWS);

  return (
    <section className="space-y-3 rounded-xl border border-border bg-card p-4">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <h3 className="text-sm font-medium">{L("App::IssueTrendClusters")}</h3>
        <span className="text-xs text-muted-foreground">
          {day ? L("App::IssueTrendOnlyDay", dayName(day)) : L("App::IssueTrendWholePeriod")} · {L("App::IssueTrendClustersNote")}
        </span>
        <div className="ml-auto flex items-center gap-2">
          {day ? (
            <Button variant="ghost" size="sm" onClick={props.onClear}>
              {L("App::IssueTrendShowPeriod")}
            </Button>
          ) : null}
          <ToggleGroup
            type="single"
            variant="outline"
            size="sm"
            value={sort}
            aria-label={L("App::IssueTrendSort")}
            onValueChange={(value) => {
              if (value === "people" || value === "share") setSort(value);
            }}
          >
            <ToggleGroupItem value="people">{L("App::IssueTrendSortPeople")}</ToggleGroupItem>
            <ToggleGroupItem value="share">{L("App::IssueTrendSortShare")}</ToggleGroupItem>
          </ToggleGroup>
        </div>
      </div>

      {rows.length === 0 ? (
        <p className="text-sm text-muted-foreground">{L("App::IssueTrendClustersEmpty")}</p>
      ) : (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{L("App::IssueTrendColDate")}</TableHead>
              <TableHead>{L("App::IssueTrendColPlace")}</TableHead>
              <TableHead>{L("App::IssueTrendColType")}</TableHead>
              <TableHead>{L("App::IssueTrendColShare")}</TableHead>
              <TableHead>{L("App::IssueTrendColFacts")}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {shown.map((c) => {
              const known = orderFacts(model.facts.get(c.key) ?? []);
              const facts = known.map(factText);
              const isOpen = open === c.key;
              const percent = c.share == null ? null : Math.round(c.share * 100);
              return (
                <Fragment key={c.key}>
                  <TableRow>
                    <TableCell className="whitespace-nowrap tabular-nums">
                      <button
                        type="button"
                        aria-expanded={isOpen}
                        onClick={() => setOpen(isOpen ? null : c.key)}
                        className="inline-flex items-center gap-1 rounded-sm underline-offset-4 hover:underline"
                      >
                        {isOpen ? <ChevronDown width={14} height={14} /> : <ChevronRight width={14} height={14} />}
                        {dayName(c.date)}
                      </button>
                    </TableCell>
                    <TableCell>{placeName(c.groupId, c.shiftId)}</TableCell>
                    <TableCell className="whitespace-nowrap">
                      <span className="inline-flex items-center gap-1.5">
                        <Swatch type={c.type.key} />
                        {L(c.type.label)}
                      </span>
                    </TableCell>
                    <TableCell className="whitespace-nowrap tabular-nums">
                      <span className="inline-flex items-center gap-2">
                        <span aria-hidden className="h-2 w-20 overflow-hidden rounded-full bg-muted">
                          <span className="block h-full bg-muted-foreground" style={{ width: `${Math.min(100, percent ?? 0)}%` }} />
                        </span>
                        <span>
                          <span className="font-medium">{c.employeeIds.length}</span>/{c.scheduled || "—"}
                          {percent == null ? null : ` · ${percent}%`}
                        </span>
                      </span>
                    </TableCell>
                    <TableCell className="min-w-56 whitespace-normal">
                      {facts[0] ?? "—"}
                      {facts.length > 1 ? <span className="text-muted-foreground"> {L("App::IssueTrendMoreFacts", facts.length)}</span> : null}
                    </TableCell>
                  </TableRow>
                  {isOpen ? (
                    <TableRow className="hover:bg-transparent">
                      <TableCell colSpan={5} className="whitespace-normal bg-muted/40">
                        <ClusterDetail
                          code={props.code}
                          model={model}
                          cluster={c}
                          facts={facts}
                          mask={selectedMask(selected)}
                          hasNoRecord={known.some((f) => f.kind === FACT_KIND.WeComNoRecord)}
                        />
                      </TableCell>
                    </TableRow>
                  ) : null}
                </Fragment>
              );
            })}
          </TableBody>
        </Table>
      )}
      {rows.length > CLUSTER_ROWS ? (
        <Button variant="outline" size="sm" onClick={() => setExpandedAll((v) => !v)}>
          {expandedAll ? L("App::IssueTrendCollapse") : L("App::IssueTrendExpand", rows.length)}
        </Button>
      ) : null}
    </section>
  );
}

function ClusterDetail(props: { code: string; model: Model; cluster: ClusterRow; facts: string[]; mask: number; hasNoRecord: boolean }) {
  const L = useLocalization();
  const { cluster, model } = props;
  const without = cluster.scheduled - cluster.employeeIds.length;
  const distribution = dayDistribution(model.rows, cluster.employeeIds, props.mask);
  const types = [1, 2, 4, 8, 16, 32].filter((bit) => (cluster.type.bits & bit) !== 0).join(",");
  return (
    <div className="space-y-2 py-1 text-sm">
      <ul className="list-disc space-y-0.5 pl-5">
        {props.facts.map((text) => (
          <li key={text}>{text}</li>
        ))}
        {without >= 0 ? <li>{L("App::IssueTrendWithout", without)}</li> : null}
        <li>
          {L(
            "App::IssueTrendDistribution",
            distribution.map(([days, people]) => L("App::IssueTrendDistributionItem", days, people)).join(L("App::IssueTrendListSeparator")),
          )}
        </li>
      </ul>
      <div className="flex flex-wrap gap-1.5">
        {cluster.employeeIds.map((id) => (
          <PersonLink
            key={id}
            code={props.code}
            employeeId={id}
            model={model}
            className="rounded-md border border-border bg-card px-2 py-0.5 text-xs"
          />
        ))}
      </div>
      <div className="flex flex-wrap gap-2">
        <Button asChild variant="outline" size="sm">
          <Link to="/periods/$code/issues" params={{ code: props.code }} search={{ from: cluster.date, to: cluster.date, types }}>
            {L("App::IssueTrendOpenIssues")}
            <ChevronRight width={14} height={14} />
          </Link>
        </Button>
        {cluster.type.key === "absent" && props.hasNoRecord ? (
          <Button asChild variant="outline" size="sm">
            <Link to="/periods/$code/wecom-no-record" params={{ code: props.code }}>
              {L("App::IssueTrendOpenNoRecord")}
              <ChevronRight width={14} height={14} />
            </Link>
          </Button>
        ) : null}
      </div>
    </div>
  );
}

function PeopleTabs(props: { code: string; model: Model; selected: TrendTypeKey[] }) {
  const L = useLocalization();
  const { model, selected } = props;
  const [view, setView] = useState<"repeat" | "silent">("repeat");
  const [pickedType, setPickedType] = useState<TrendTypeKey>("late");
  const hasSilent = selected.includes("absent") && model.silent.length > 0;
  const current = hasSilent ? view : "repeat";
  const type = TREND_TYPES.find((t) => t.key === (selected.includes(pickedType) ? pickedType : selected[0])) ?? TREND_TYPES[0];

  return (
    <section className="space-y-3 rounded-xl border border-border bg-card p-4">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <ToggleGroup
          type="single"
          variant="outline"
          size="sm"
          value={current}
          onValueChange={(value) => {
            if (value === "repeat" || value === "silent") setView(value);
          }}
        >
          <ToggleGroupItem value="repeat">{L("App::IssueTrendRepeat")}</ToggleGroupItem>
          {hasSilent ? <ToggleGroupItem value="silent">{L("App::IssueTrendSilent", model.silent.length)}</ToggleGroupItem> : null}
        </ToggleGroup>
        <span className="text-xs text-muted-foreground">{L("App::IssueTrendWholePeriodFixed")}</span>
        {current === "repeat" ? (
          <ToggleGroup
            type="single"
            variant="outline"
            size="sm"
            className="sm:ml-auto"
            value={type.key}
            onValueChange={(value) => {
              const picked = TREND_TYPES.find((t) => t.key === value);
              if (picked) setPickedType(picked.key);
            }}
          >
            {TREND_TYPES.filter((t) => selected.includes(t.key)).map((t) => (
              <ToggleGroupItem key={t.key} value={t.key}>
                {L(t.label)}
              </ToggleGroupItem>
            ))}
          </ToggleGroup>
        ) : null}
      </div>
      {current === "repeat" ? <RepeatList code={props.code} model={model} type={type.key} /> : <SilentList code={props.code} model={model} />}
    </section>
  );
}

function LateBins(props: { model: Model }) {
  const L = useLocalization();
  const late = matching(props.model.rows, TREND_TYPES[2].bits);
  const bins = lateBins(props.model.rows);
  const max = Math.max(1, ...bins.map((b) => b.count));
  return (
    <div className="space-y-2">
      <p className="text-xs text-muted-foreground">
        {L("App::IssueTrendLateNote", peopleCount(late, TREND_TYPES[2].bits), late.length, late.reduce((a, r) => a + r.lateMinutes, 0))}
      </p>
      <div className="flex flex-wrap gap-2">
        {bins.map((b) => (
          <div key={b.from} className="max-w-28 flex-[1_1_3.75rem] text-center text-xs text-muted-foreground">
            <div className="flex h-14 items-end justify-center">
              <span className="block w-8 rounded-t-sm" style={{ height: `${(b.count / max) * 100}%`, background: TYPE_FILL.late }} />
            </div>
            <p className="font-medium tabular-nums text-foreground">{b.count}</p>
            <p className="tabular-nums">
              {b.to == null ? L("App::IssueTrendLateOver", b.from) : L("App::IssueTrendLateRange", b.from, b.to)}
            </p>
          </div>
        ))}
      </div>
    </div>
  );
}

function RepeatList(props: { code: string; model: Model; type: TrendTypeKey }) {
  const L = useLocalization();
  const dayName = useDayName();
  const { model } = props;
  const placeName = usePlaceName(model);
  const type = TREND_TYPES.find((t) => t.key === props.type) ?? TREND_TYPES[0];
  const silentIds = useMemo(() => new Set(model.silent.map((s) => s.employeeId ?? "")), [model]);
  const list = repeats(model.rows, type, silentIds);
  const weeks = weeksOf(datesOf(model.from, model.through));
  const hasMinutes = type.key === "late" || type.key === "early";

  return (
    <div className="space-y-3">
      {type.key === "late" ? <LateBins model={model} /> : null}
      {list.length === 0 ? (
        <p className="text-sm text-muted-foreground">{L("App::IssueTrendRepeatEmpty")}</p>
      ) : (
        <>
          <p className="text-xs text-muted-foreground">{L("App::IssueTrendRepeatNote", list.length, Math.min(REPEAT_ROWS, list.length))}</p>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{L("App::IssueTrendColPerson")}</TableHead>
                <TableHead>{L("App::IssueTrendColPlace")}</TableHead>
                <TableHead>{L("App::IssueTrendColDays")}</TableHead>
                {hasMinutes ? <TableHead>{L("App::IssueTrendColTotal")}</TableHead> : null}
                {hasMinutes ? <TableHead>{L("App::IssueTrendColMax")}</TableHead> : null}
                <TableHead>{L("App::IssueTrendColWhich")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {list.slice(0, REPEAT_ROWS).map((p) => {
                const last = p.rows[p.rows.length - 1];
                const byDate = new Map(p.rows.map((r) => [r.date, r]));
                return (
                  <TableRow key={p.employeeId}>
                    <TableCell>
                      <PersonLink code={props.code} employeeId={p.employeeId} model={model} className="font-medium" />
                    </TableCell>
                    <TableCell>{placeName(last.groupId, last.shiftId)}</TableCell>
                    <TableCell className="tabular-nums">{L("App::IssueTrendDays", p.rows.length)}</TableCell>
                    {hasMinutes ? <TableCell className="tabular-nums">{L("App::IssueTrendMinutes", p.total)}</TableCell> : null}
                    {hasMinutes ? <TableCell className="tabular-nums">{L("App::IssueTrendMinutes", p.max)}</TableCell> : null}
                    <TableCell className="min-w-72 whitespace-normal">
                      <span aria-hidden className="flex gap-2">
                        {weeks.map((week) => (
                          <span key={week[0]} className="flex gap-0.5">
                            {week.map((date) => {
                              const hit = byDate.get(date);
                              return (
                                <span
                                  key={date}
                                  title={hit ? `${dayName(date)}${hasMinutes ? ` ${L("App::IssueTrendMinutes", minutesOf(hit, type.key))}` : ""}` : dayName(date)}
                                  className="h-4 w-2 rounded-xs"
                                  style={{ background: hit ? TYPE_FILL[type.key] : "var(--muted)" }}
                                />
                              );
                            })}
                          </span>
                        ))}
                      </span>
                      <span className="mt-1 block text-xs tabular-nums text-muted-foreground">
                        {L("App::IssueTrendWhichDays", p.rows.map((r) => Number(r.date.slice(8))).join(L("App::IssueTrendSlotSeparator")))}
                      </span>
                    </TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        </>
      )}
    </div>
  );
}

function SilentList(props: { code: string; model: Model }) {
  const L = useLocalization();
  const { model } = props;
  const placeName = usePlaceName(model);
  const account = (s: Silent) =>
    s.hasWeComAccount
      ? L("App::IssueTrendAccountBound")
      : L(s.hasSameNameUnboundAccount ? "App::IssueTrendAccountSameName" : "App::IssueTrendAccountUnbound");
  const roster = (s: Silent) => (s.inLatestRoster == null ? "—" : L(s.inLatestRoster ? "App::IssueTrendInRoster" : "App::IssueTrendNotInRoster"));
  const hasReport = showReportColumn(model.silent);
  const report = (s: Silent) => {
    if (!s.weComReportMissing) return "—";
    if (!s.weComReportMissingFrom) return L("App::IssueTrendReportNever");
    return L("App::IssueTrendReportSince", reportDate(isoDate(s.weComReportMissingFrom), model.from, model.to));
  };
  return (
    <div className="space-y-3">
      <p className="text-xs text-muted-foreground">{L("App::IssueTrendSilentNote")}</p>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{L("App::IssueTrendColPerson")}</TableHead>
            <TableHead>{L("App::IssueTrendColPlace")}</TableHead>
            <TableHead>{L("App::IssueFlag:Absent")}</TableHead>
            <TableHead>{L("App::IssueTrendColLastPunch")}</TableHead>
            <TableHead>{L("App::IssueTrendColAccount")}</TableHead>
            <TableHead>{L("App::IssueTrendColRoster")}</TableHead>
            {hasReport ? <TableHead>{L("App::IssueTrendColReport")}</TableHead> : null}
          </TableRow>
        </TableHeader>
        <TableBody>
          {model.silent.map((s) => {
            const last = model.rows.filter((r) => r.employeeId === s.employeeId).at(-1);
            return (
              <TableRow key={s.employeeId}>
                <TableCell>
                  <PersonLink code={props.code} employeeId={s.employeeId ?? ""} model={model} className="font-medium" />
                </TableCell>
                <TableCell>{last ? placeName(last.groupId, last.shiftId) : "—"}</TableCell>
                <TableCell className="tabular-nums">{L("App::IssueTrendDays", s.absentDays ?? 0)}</TableCell>
                <TableCell>
                  <Instant value={s.lastPunchTimeUtc} empty={L("App::IssueTrendNeverPunched")} />
                </TableCell>
                <TableCell>{account(s)}</TableCell>
                <TableCell>{roster(s)}</TableCell>
                {hasReport ? <TableCell className="tabular-nums">{report(s)}</TableCell> : null}
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );
}
