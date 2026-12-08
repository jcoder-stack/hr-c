import { useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { ChevronLeft, ChevronRight } from "lucide-react";
import { useState, useMemo } from "react";
import {
  useGetApiAttendancePeriodsCodeOvertimeReviews,
  usePostApiAttendancePeriodsCodeOvertimeReviewsResolve,
} from "@/api/endpoints/overtime-review/overtime-review";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import type {
  JcStackAttendanceSettlementOvertimeReviewDto as OvertimeRow,
  JcStackAttendanceSettlementFrontlineReconcileResultDto as Result,
  JcStackAttendanceSettlementFrontlineWorkbenchPersonDto as WorkbenchPerson,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { toDateInput } from "@/components/attendance/time";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";
import { dayOfWeek, OVERTIME_BASIS, WEEKDAY_KEYS } from "@/routes/_layout/_authed/periods/$code/-overtime-review";
import type { DayTarget } from "@/routes/_layout/_authed/periods/$code/frontline/-day-sheet";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";
import {
  DecisionSegment,
  useDecisionActions,
  usePersonBatch,
} from "@/routes/_layout/_authed/periods/$code/frontline/-reconcile-parts";
import { refreshFrontline } from "@/routes/_layout/_authed/periods/$code/frontline/-refresh";
import { MONTH_SOURCE_KEYS, MonthFigure, overtimeMonth, twoWay } from "@/routes/_layout/_authed/periods/$code/frontline/-month-figure";
import {
  type CalendarCell,
  datesBetween,
  LEAVE_ISSUES,
  type LineState,
  majorityBasis,
  type MonthSource,
  monthOdd,
  neighbours,
  type OvertimeSource,
  overtimeSources,
  personCalendar,
  REGULAR_ISSUES,
} from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";
import { DECISION, pendingDayRows } from "@/routes/_layout/_authed/reconcile/-frontline";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import { DAY_KIND, DAY_KIND_KEYS } from "@/routes/_layout/_authed/schedules/-roster";

/** 与加班两行按钮同宽同字重（原型 .decide 按钮）。 */
const BATCH_BUTTON = "min-w-13 text-[13px] font-semibold";

type Segment = { key: "regular" | "overtime" | "leave"; rows: ReturnType<typeof pendingDayRows> };

/**
 * 本人批量：正班、加班、请假各一组，系统在前。
 * 加班开了核对时给「以系统（全部）」与「照多数（一方不同的天）」；没开时与正班、请假一样按天以系统 / 以文员。
 */
function PersonBatchBar(props: {
  code: string;
  name: string;
  result: Result;
  people: NonNullable<Result["people"]>;
  overtime: OvertimeRow[];
  /** 加班核对取到了没有；没取到时不能说没有待处理。 */
  overtimeKnown: boolean;
  onResultChange: (result: Result) => void;
  onOvertimeChange: () => void;
}) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const { submit, busy } = useDecisionActions(props.code, props.result, props.onResultChange);
  const batch = usePersonBatch(submit, busy);
  const resolve = usePostApiAttendancePeriodsCodeOvertimeReviewsResolve();
  const [overtimeMode, setOvertimeMode] = useState<"system" | "majority" | null>(null);
  const pending = pendingDayRows(props.people);
  const of = (mask: number) => pending.filter((r) => ((r.day.issues ?? 0) & mask) !== 0);
  const segments: Segment[] = [
    { key: "regular", rows: of(REGULAR_ISSUES) },
    { key: "leave", rows: of(LEAVE_ISSUES) },
  ];
  const overtimePending = props.overtime.filter((r) => r.pending);
  const oddRows = overtimePending.filter((r) => majorityBasis(r.threeWay) !== undefined);
  const targets = overtimeMode === "system" ? overtimePending : overtimeMode === "majority" ? oddRows : [];
  if (!canDecide) return null;
  if (segments.every((s) => s.rows.length === 0) && overtimePending.length === 0)
    return !props.overtimeKnown ? null : (
      <div className="rounded-lg border bg-card px-3 py-2">
        <StatusBadge status="success">{L("App::FrontlineDrawer:NothingPending")}</StatusBadge>
      </div>
    );

  const resolveOvertime = async () => {
    if (targets.length === 0) return;
    const groups = new Map<number, OvertimeRow[]>();
    for (const r of targets) {
      const basis = overtimeMode === "system" ? OVERTIME_BASIS.System : (majorityBasis(r.threeWay) ?? OVERTIME_BASIS.System);
      groups.set(basis, [...(groups.get(basis) ?? []), r]);
    }
    try {
      for (const [basis, rows] of groups)
        await resolve.mutateAsync({
          code: props.code,
          data: { basis: basis as 0 | 3, days: rows.map((r) => ({ employeeId: r.employeeId, date: r.date?.slice(0, 10) })) },
        });
      toast.success(L("App::OvertimeReview:ResolvedToast", targets.length));
    } catch (error) {
      showError(error);
    } finally {
      setOvertimeMode(null);
      props.onOvertimeChange();
      await refreshFrontline(queryClient, props.code);
    }
  };
  const label = (key: Segment["key"], n: number) =>
    L(key === "regular" ? "App::FrontlineDrawer:RegularDays" : key === "overtime" ? "App::FrontlineDrawer:OvertimeDays" : "App::FrontlineDrawer:LeaveDays", n);

  return (
    <div className="flex flex-wrap items-center gap-x-6 gap-y-2 rounded-lg border bg-card px-3 py-2 text-sm">
      {segments.map((segment) =>
        segment.rows.length > 0 ? (
          <div key={segment.key} className="flex items-center gap-2">
            <span className="text-muted-foreground">{label(segment.key, segment.rows.length)}</span>
            <DecisionSegment
              disabled={busy}
              options={[
                { value: "system", label: L("App::Frontline:KeepSystemShort"), className: BATCH_BUTTON },
                { value: "clerk", label: L("App::Frontline:UseClerkShort"), className: BATCH_BUTTON },
              ]}
              onSelect={(next) => batch.open(props.people, next === "clerk" ? DECISION.UseClerk : DECISION.KeepSystem, segment.rows)}
            />
          </div>
        ) : null,
      )}
      {overtimePending.length > 0 ? (
        <div className="flex items-center gap-2">
          <span className="text-muted-foreground">{label("overtime", overtimePending.length)}</span>
          <DecisionSegment
            disabled={resolve.isPending}
            options={[
              { value: "system", label: L("App::Frontline:KeepSystemShort"), sub: L("App::FrontlineDrawer:All") },
              {
                value: "majority",
                label: L("App::OvertimeThreeWay:Majority"),
                sub: L("App::FrontlineDrawer:OddDays", oddRows.length),
                disabled: oddRows.length === 0,
                title: L("App::FrontlineDrawer:MajorityHint"),
              },
            ]}
            onSelect={(next) => setOvertimeMode(next as "system" | "majority")}
          />
        </div>
      ) : null}
      {batch.dialog}
      <AlertDialog open={overtimeMode !== null} onOpenChange={(open) => (open ? undefined : setOvertimeMode(null))}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {L("App::OvertimeReview:PersonConfirmTitle", props.name, L(overtimeMode === "majority" ? "App::OvertimeThreeWay:Majority" : "App::Frontline:KeepSystemShort"))}
            </AlertDialogTitle>
            <AlertDialogDescription>
              {overtimeMode === "majority"
                ? L("App::FrontlineDrawer:MajorityBody", oddRows.length, overtimePending.length - oddRows.length)
                : L("App::FrontlineWorkbench:BatchOvertimeBody", overtimePending.length, 0)}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={resolve.isPending}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={resolve.isPending || targets.length === 0}
              onClick={(event) => {
                event.preventDefault();
                void resolveOvertime();
              }}
            >
              {L(overtimeMode === "majority" ? "App::OvertimeThreeWay:Majority" : "App::Frontline:KeepSystemShort")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}

/** 考勤明细、上一人、下一人：抽屉里放在标题栏右侧，单独的页面放在面板顶上。 */
export function PersonNav(props: { code: string; employeeId: string; people: WorkbenchPerson[]; onPerson: (employeeId: string) => void }) {
  const L = useLocalization();
  const { prev, next } = neighbours(props.people, props.employeeId);
  const me = props.people.find((p) => p.employeeId === props.employeeId);
  return (
    <div className="flex shrink-0 flex-wrap items-center gap-2">
      <EmployeePeriodLink code={props.code} employeeId={props.employeeId} name={me?.name} className="mr-1 whitespace-nowrap text-sm text-muted-foreground">
        {L("App::FrontlineWorkbench:AttendanceDetail")}
      </EmployeePeriodLink>
      <Button variant="outline" size="sm" disabled={!prev} onClick={() => prev?.employeeId && props.onPerson(prev.employeeId)}>
        <ChevronLeft width={14} height={14} />
        {L("App::FrontlineWorkbench:PrevPerson")}
      </Button>
      <Button variant="outline" size="sm" disabled={!next} onClick={() => next?.employeeId && props.onPerson(next.employeeId)}>
        {L("App::FrontlineWorkbench:NextPerson")}
        <ChevronRight width={14} height={14} />
      </Button>
    </div>
  );
}

/** 月历从周一排起。 */
const WEEK_ORDER = [1, 2, 3, 4, 5, 6, 0];


/** 个人核对的副标题：账号 · 部门 · 计薪方式 · 文员表 · 周期。 */
export function personSubtitle(L: ReturnType<typeof useLocalization>, code: string, me: WorkbenchPerson | undefined): string {
  return [me?.weComAccount, me?.department?.split("/").at(-1), me?.payType != null ? L(PAY_TYPE_KEYS[me.payType]) : undefined, me?.source, code]
    .filter(Boolean)
    .join(" · ");
}

/**
 * 个人核对：上一人 / 下一人、三项月合计与月历，点某天交给调用方开当天核对抽屉。
 * 工作台里放在抽屉中弹出，单独的路由页也用它；HR 在工作台逐人看时不离开列表。
 */
export function FrontlinePersonPanel(props: {
  code: string;
  employeeId: string;
  people: WorkbenchPerson[];
  result: Result | null | undefined;
  onPerson: (employeeId: string) => void;
  onOpenDay: (target: DayTarget) => void;
  /** 给了才出本人批量栏：批量以文员 / 以系统要把新的核对结果交回调用方。 */
  onResultChange?: (result: Result) => void;
  /** 上一人 / 下一人由调用方摆进抽屉标题栏时，面板里不再摆一行。 */
  navInHeader?: boolean;
  /** 给了才在合计卡下出「在某页签处理」：跳到那个页签、只看这个人。 */
  onGo?: (tab: "regular" | "overtime" | "leave", person: WorkbenchPerson) => void;
}) {
  const L = useLocalization();
  const { code, employeeId } = props;
  const periodQuery = useGetApiAttendancePeriodsCode(code);
  const period = periodQuery.data;
  const overtime = useGetApiAttendancePeriodsCodeOvertimeReviews(code, { EmployeeId: employeeId, MaxResultCount: 100 });
  const me = props.people.find((p) => p.employeeId === employeeId);
  const people = useMemo(() => (props.result?.people ?? []).filter((p) => p.employeeId === employeeId), [props.result, employeeId]);
  const overtimeKnown = overtime.data !== undefined;
  const overtimeRows = useMemo(() => (overtime.data ? (overtime.data.items ?? []) : undefined), [overtime.data]);
  const overtimeFailed = !overtimeKnown && overtime.isError;
  const periodFailed = !period && periodQuery.isError;
  const cells = useMemo(() => {
    if (!period?.dateFrom || !period.dateTo) return [];
    return personCalendar(datesBetween(toDateInput(period.dateFrom), toDateInput(period.dateTo)), people, overtimeRows);
  }, [period?.dateFrom, period?.dateTo, people, overtimeRows]);
  // 选过「以文员 / 以系统」或定过加班依据的天才算「已处理」；从来没差异的就是一致，别让人以为有谁处理过
  const decided = useMemo(() => {
    const days = people.flatMap((p) => p.days ?? []).filter((d) => (d.decision ?? DECISION.None) !== DECISION.None);
    const count = (mask: number) => days.filter((d) => ((d.issues ?? 0) & mask) !== 0).length;
    const overtimeDecided = (overtime.data?.items ?? []).filter((r) => r.confirmed && r.basis != null).length;
    return { regular: count(REGULAR_ISSUES), leave: count(LEAVE_ISSUES), overtime: overtimeDecided };
  }, [people, overtime.data]);
  const leading = cells.length > 0 ? WEEK_ORDER.indexOf(dayOfWeek(cells[0].date)) : 0;

  return (
    <div className="space-y-4">
      {props.navInHeader ? null : <PersonNav code={code} employeeId={employeeId} people={props.people} onPerson={props.onPerson} />}

      {props.result && props.onResultChange ? (
        <PersonBatchBar
          code={code}
          name={me?.name ?? ""}
          result={props.result}
          people={people}
          overtime={overtime.data?.items ?? []}
          overtimeKnown={overtimeKnown}
          onResultChange={props.onResultChange}
          onOvertimeChange={() => void overtime.refetch()}
        />
      ) : null}

      {overtimeFailed || periodFailed ? (
        <LoadFailed
          text={L(periodFailed ? "App::Frontline:PersonLoadFailed" : "App::FrontlineDrawer:OvertimeLoadFailed")}
          busy={overtime.isFetching || periodQuery.isFetching}
          onRetry={() => {
            if (overtimeFailed) void overtime.refetch();
            if (periodFailed) void periodQuery.refetch();
          }}
        />
      ) : null}

      <div className="grid gap-3 sm:grid-cols-3">
        <TotalCard
          title={L("App::FrontlineWorkbench:Regular")}
          known={me !== undefined}
          figures={twoFigures(me?.regularSystem, me?.regularClerk)}
          pending={me?.regularPending}
          decided={decided.regular}
          onGo={props.onGo && me ? () => props.onGo?.("regular", me) : undefined}
        />
        <TotalCard
          title={L("App::FrontlineWorkbench:Overtime")}
          known={me !== undefined}
          figures={overtimeFigures(me)}
          pending={me?.overtimePending}
          decided={decided.overtime}
          onGo={props.onGo && me ? () => props.onGo?.("overtime", me) : undefined}
        />
        <TotalCard
          title={L("App::FrontlineWorkbench:Leave")}
          known={me !== undefined}
          figures={twoFigures(me?.leaveSystem, me?.leaveClerk)}
          pending={me?.leavePending}
          decided={decided.leave}
          note={(me?.leaveSlipMissing ?? 0) > 0 ? L("App::FrontlineWorkbench:SlipMissingDays", me?.leaveSlipMissing ?? 0) : undefined}
          onGo={props.onGo && me ? () => props.onGo?.("leave", me) : undefined}
        />
      </div>

      <Card className="gap-3 py-4">
        <CardHeader className="flex flex-wrap items-center justify-between gap-2 px-4">
          <CardTitle className="text-base font-medium">{code}</CardTitle>
          <div className="flex flex-wrap items-center gap-4 text-xs text-muted-foreground">
            <span className="flex items-center gap-1.5">
              <span className={cn("inline-block h-3 w-4 rounded-sm", LINE_TONE.pending)} />
              {L("App::FrontlineDrawer:LegendLinePending")}
            </span>
            <span className="flex items-center gap-1.5">
              <span className={cn("inline-block h-3 w-4 rounded-sm", LINE_TONE.decided)} />
              {L("App::FrontlineDrawer:LegendLineDecided")}
            </span>
            <span>{L("App::FrontlineDrawer:LegendLines")}</span>
          </div>
        </CardHeader>
        <CardContent className="px-4">
          {cells.length === 0 ? (
            <Skeleton className="h-96 w-full" />
          ) : (
            <div className="grid grid-cols-7 gap-1.5">
              {WEEK_ORDER.map((d) => (
                <div key={d} className="px-1 text-center text-xs text-muted-foreground">
                  {L(WEEKDAY_KEYS[d])}
                </div>
              ))}
              {Array.from({ length: leading }, (_, i) => (
                <div key={`blank-${i}`} />
              ))}
              {cells.map((cell) => (
                <DayCell key={cell.date} cell={cell} onOpen={() => props.onOpenDay({ employeeId, date: cell.date })} />
              ))}
            </div>
          )}
        </CardContent>
      </Card>
    </div>
  );
}

type Figure = { source: MonthSource; value: number | null | undefined; odd?: boolean; delta?: number };

function twoFigures(system: number | undefined, clerk: number | null | undefined): Figure[] {
  const { odd, delta } = twoWay(system, clerk);
  return [
    { source: "system", value: system ?? 0, odd: odd === "system", delta },
    { source: "clerk", value: clerk },
  ];
}

function overtimeFigures(me: WorkbenchPerson | undefined): Figure[] {
  if (!me) return [];
  const values = overtimeMonth(me);
  const odd = monthOdd(values);
  return (["system", "request", "clerk"] as const).map((source) => ({ source, value: values[source], odd: odd === source }));
}

/** 一项月合计：系统、（加班多申请）、文员分开写，不一样的一方标橙；有待处理时下面给去页签处理的入口。 */
function TotalCard(props: { title: string; known: boolean; figures: Figure[]; pending?: number; decided?: number; note?: string; onGo?: () => void }) {
  const L = useLocalization();
  const pending = props.pending ?? 0;
  return (
    <Card className="gap-2 py-3">
      <CardHeader className="flex flex-row items-center justify-between gap-2 px-3">
        <CardDescription className="text-xs">{L("App::FrontlineDrawer:TotalTitle", props.title)}</CardDescription>
        {!props.known ? null : pending > 0 ? (
          <StatusBadge status="warning">{L("App::FrontlineDrawer:DaysPending", pending)}</StatusBadge>
        ) : (props.decided ?? 0) > 0 ? (
          <StatusBadge status="info">{L("App::FrontlineDrawer:Decided", props.decided ?? 0)}</StatusBadge>
        ) : (
          <StatusBadge status="success">{L("App::FrontlineDrawer:Agreed")}</StatusBadge>
        )}
      </CardHeader>
      <CardContent className="flex flex-wrap items-start gap-4 px-3">
        {props.figures.map((f) => (
          <div key={f.source} className="flex flex-col">
            <span className="text-[11px] text-muted-foreground">{L(MONTH_SOURCE_KEYS[f.source])}</span>
            <span className="text-lg">
              <MonthFigure value={f.value} odd={f.odd} delta={f.delta} />
            </span>
          </div>
        ))}
      </CardContent>
      {props.note ? <p className="px-3 text-xs text-muted-foreground">{props.note}</p> : null}
      {pending > 0 && props.onGo ? (
        <Button variant="link" size="sm" className="h-auto w-max px-3 py-0 text-xs" onClick={props.onGo}>
          {L("App::FrontlineDrawer:GoTab", props.title)}
          <ChevronRight width={14} height={14} />
        </Button>
      ) : null}
    </Card>
  );
}

const LINE_TONE: Record<LineState, string> = {
  pending: "bg-status-warning/15 font-semibold text-status-warning",
  decided: "bg-status-success/15 text-status-success",
  same: "",
  unknown: "text-muted-foreground",
};

const SHORT_SOURCE: Record<OvertimeSource, string> = {
  system: "App::FrontlineDrawer:ShortSystem",
  request: "App::FrontlineDrawer:ShortRequest",
  clerk: "App::FrontlineDrawer:ShortClerk",
};

/** 一格三行：正 / 加 / 假；只有差的那一行上色，写成「系 4.0 ≠ 8.0」「申 2.0 ≠ 3.0」「无假单 ⊙」，一致的行只写数。 */
function DayCell(props: { cell: CalendarCell; onOpen: () => void }) {
  const L = useLocalization();
  const { cell } = props;
  const { lines, day } = cell;
  const h = (v: number | null | undefined) => (v == null ? "—" : v.toFixed(1));
  const tenth = (minutes: number | null | undefined) => (minutes == null ? "—" : (Math.round(minutes / 6) / 10).toFixed(1));
  const blank = (v: number | null | undefined) => v == null || v === 0;

  const regular = lines.regular.differs
    ? L("App::FrontlineDrawer:Differs", L(SHORT_SOURCE.system), h(cell.regular.system), h(cell.regular.clerk))
    : blank(cell.regular.system) && blank(cell.regular.clerk)
      ? "—"
      : h(cell.regular.system ?? cell.regular.clerk);

  const row = cell.overtimeRow;
  const ot = lines.overtime;
  const overtime =
    ot.kind === "unknown"
      ? "…"
      : ot.kind === "odd" && ot.odd
      ? L("App::FrontlineDrawer:Differs", L(SHORT_SOURCE[ot.odd]), tenth(ot.oddMinutes), tenth(ot.majority))
      : ot.kind === "allDiffer" && row
        ? (["system", "request", "clerk"] as const).map((s) => tenth(overtimeSources(row)[s])).join("/")
        : ot.kind === "unrequested" && row
          ? L("App::FrontlineDrawer:Unrequested", tenth(row.systemMinutes))
          : blank(cell.overtime.system) && blank(cell.overtime.clerk)
            ? "—"
            : h(cell.overtime.system ?? cell.overtime.clerk);

  const lv = lines.leave;
  const leaveName = (day?.ourLeaves ?? []).filter((l) => (l.minutes ?? 0) > 0).map((l) => L(LEAVE_TYPE_KEYS[l.leaveType ?? -1] ?? "")).join("、");
  const leave =
    lv.kind === "slipMissing"
      ? L("App::FrontlineDrawer:SlipMissing", cell.leave.clerk ?? "")
      : lv.kind === "clerkMissing"
        ? L("App::FrontlineDrawer:ClerkMissing", leaveName)
        : lv.kind === "differs"
          ? L("App::FrontlineDrawer:Differs", L(SHORT_SOURCE.system), h(cell.leave.system), cell.leave.clerk ?? "")
          : lv.kind === "same"
            ? `${leaveName || cell.leave.clerk || ""} ${cell.leave.system ? h(cell.leave.system) : ""}`.trim()
            : "—";

  const line = (short: string, text: string, state: LineState) => (
    <span className={cn("block truncate rounded-sm px-1", text === "—" ? "text-muted-foreground" : LINE_TONE[state])} title={text}>
      <span className="mr-1 font-normal text-muted-foreground">{L(short)}</span>
      {text}
    </span>
  );
  return (
    <button
      type="button"
      onClick={props.onOpen}
      className={cn(
        "flex min-h-24 min-w-0 flex-col gap-0.5 rounded-lg border bg-card p-1.5 text-left text-xs tabular-nums hover:bg-muted focus-visible:ring-2 focus-visible:ring-ring",
        cell.state === "none" && "text-muted-foreground",
      )}
    >
      <span className="flex items-baseline justify-between gap-1 px-1">
        <span className="text-sm font-medium">{Number(cell.date.slice(8))}</span>
        {day?.ourDayKind != null && day.ourDayKind !== DAY_KIND.ScheduledWorkday ? (
          <span className="truncate text-muted-foreground">{L(DAY_KIND_KEYS[day.ourDayKind] ?? "")}</span>
        ) : null}
      </span>
      {line("App::FrontlineWorkbench:ShortRegular", regular, lines.regular.state)}
      {line("App::FrontlineWorkbench:ShortOvertime", overtime, lines.overtime.state)}
      {line("App::FrontlineWorkbench:ShortLeave", leave, lines.leave.state)}
    </button>
  );
}
