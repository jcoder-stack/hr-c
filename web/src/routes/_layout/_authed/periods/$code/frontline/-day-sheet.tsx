import { useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ChevronLeft, ChevronRight, Undo2, Wrench } from "lucide-react";
import { type ReactNode, useMemo, useState } from "react";
import { toast } from "sonner";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import { useGetApiAttendancePeriodsCodeEmployeesEmployeeId } from "@/api/endpoints/period-summary/period-summary";
import {
  useGetApiAttendancePeriodsCodeOvertimeReviews,
  usePostApiAttendancePeriodsCodeOvertimeReviewsResolve,
  usePostApiAttendancePeriodsCodeOvertimeReviewsRevoke,
} from "@/api/endpoints/overtime-review/overtime-review";
import type {
  JcStackAttendanceSettlementFrontlineDayDto as Day,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementFrontlineReconcileResultDto as Result,
  JcStackAttendanceSettlementOvertimeReviewDto as OvertimeRow,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { frontlineWorkbenchExportUrl } from "@/components/attendance/download";
import { Input } from "@/components/ui/input";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant, toDateInput } from "@/components/attendance/time";
import { useDurationFormat } from "@/components/attendance/time-format";
import { Button } from "@/components/ui/button";
import { Sheet, SheetContent, SheetDescription, SheetFooter, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Skeleton } from "@/components/ui/skeleton";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { timeOfDay as clockOf } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { dayIssues } from "@/routes/_layout/_authed/periods/$code/-day-verdict";
import { periodShowsOvertime } from "@/routes/_layout/_authed/periods/$code/-overtime";
import {
  BASIS_KEYS,
  dayOfWeek,
  OVERTIME_BASIS,
  parseOvertimeHours,
  punchClock,
  requestSpan,
  timeOfDay,
  WEEKDAY_KEYS,
} from "@/routes/_layout/_authed/periods/$code/-overtime-review";
import { DayEvidence, type PlanExtraColumn, PlanVsActual, PunchChip, TONE_BAND, TONE_TEXT } from "@/routes/_layout/_authed/periods/$code/-review-sheet";
import { hours, TheirCell, useDecisionActions } from "@/routes/_layout/_authed/periods/$code/frontline/-reconcile-parts";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";
import { MONTH_SOURCE_KEYS } from "@/routes/_layout/_authed/periods/$code/frontline/-month-figure";
import { refreshFrontline } from "@/routes/_layout/_authed/periods/$code/frontline/-refresh";
import {
  adjacentPending,
  type CalendarCell,
  datesBetween,
  type LineState,
  leaveSlipMissing,
  OVERTIME_THREE_WAY,
  overtimeEndGap,
  overtimeOddOne,
  type OvertimeSource,
  overtimeSources,
  personCalendar,
  regularGapUnexplained,
  SOURCE_ORDER,
  type SystemFact,
  systemFacts,
} from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";
import { clerkUnavailableKey, DAY_ISSUE, DECISION, type DayRow, readCompareItems, toRow } from "@/routes/_layout/_authed/reconcile/-frontline";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import { DAY_KIND_KEYS } from "@/routes/_layout/_authed/schedules/-roster";

export type DayTarget = { employeeId: string; date: string };

/**
 * 一线核对抽屉。HR 好判断的差异在工作台表格里就定了，点开这张的是看不明白为什么对不上的天，
 * 所以先说差在哪、系统记了什么，要做的决定连同依据的数字摆在原因旁边；一致的项不摆按钮。
 * 下面是系统证据（与日复核抽屉同一套），底部跳本人上一个 / 下一个待核日。
 */
export function FrontlineDaySheet(props: {
  code: string;
  target: DayTarget | null;
  result: Result | null | undefined;
  onResultChange: (r: Result) => void;
  onNavigate: (target: DayTarget) => void;
  /** 给了就在原地弹出个人核对，不给就跳个人核对页。 */
  onOpenPerson?: (employeeId: string) => void;
  onCorrect: (target: DayTarget) => void;
  onClose: () => void;
}) {
  const { target } = props;
  return (
    <Sheet open={target !== null} onOpenChange={(open) => (open ? undefined : props.onClose())}>
      <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl">
        {target ? <DaySheetBody key={`${target.employeeId}|${target.date}`} {...props} target={target} /> : null}
      </SheetContent>
    </Sheet>
  );
}

function DaySheetBody(props: Parameters<typeof FrontlineDaySheet>[0] & { target: DayTarget }) {
  const L = useLocalization();
  const { code, target, result } = props;
  const period = useGetApiAttendancePeriodsCode(code).data;
  const employee = useGetApiAttendancePeriodsCodeEmployeesEmployeeId(code, target.employeeId);
  const overtimeQuery = useGetApiAttendancePeriodsCodeOvertimeReviews(code, { EmployeeId: target.employeeId, MaxResultCount: 100 });
  const overtimeKnown = overtimeQuery.data !== undefined;
  const overtimeRows = useMemo(() => (overtimeQuery.data ? (overtimeQuery.data.items ?? []) : undefined), [overtimeQuery.data]);

  const people = useMemo(() => (result?.people ?? []).filter((p) => p.employeeId === target.employeeId), [result, target.employeeId]);
  const cells = useMemo(() => {
    if (!period?.dateFrom || !period.dateTo) return [];
    return personCalendar(datesBetween(toDateInput(period.dateFrom), toDateInput(period.dateTo)), people, overtimeRows);
  }, [period?.dateFrom, period?.dateTo, people, overtimeRows]);
  const cell = cells.find((c) => c.date === target.date);
  const person = people.find((p) => (p.days ?? []).some((d) => d.date === target.date));
  const row = cell?.day && person ? toRow(person, cell.day) : undefined;
  const adjacent = adjacentPending(cells, target.date);

  const day = employee.data?.days?.find((d) => d.date === target.date);
  const name = employee.data?.summary?.employeeName ?? person?.name ?? "";
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);

  const overtimeRow = cell?.overtimeRow;
  const pendingLeft = cells.filter((c) => c.state === "pending" && c.date !== target.date).length;
  const summary = employee.data?.summary;
  const subtitle = [
    person?.weComAccount,
    person?.department ?? summary?.departmentName,
    summary?.payType != null ? L(PAY_TYPE_KEYS[summary.payType]) : undefined,
    person?.attendanceGroup ?? summary?.attendanceGroupName,
  ].filter(Boolean);

  const overtimeColumn = useOvertimeColumn(overtimeRow);
  const overtimeDecided = overtimeRow?.confirmed === true && overtimeRow.basis != null;
  // 休息日有卡没配成对的天，申请与打卡一致也不算待核，但没定之前一直要提示
  const unpaired = overtimeDecided ? 0 : (overtimeRow?.unpairedPunchCount ?? 0);
  const overtimePending = !!overtimeRow && !overtimeDecided && (overtimeRow.pending === true || overtimeRow.clerkMismatch === true || unpaired > 0);
  const lines = cell?.lines;
  const regularState = lines?.regular.state ?? "same";
  const leaveState = lines?.leave.state ?? "same";
  const overtimeState: LineState = !overtimeKnown ? "unknown" : overtimePending ? "pending" : overtimeDecided ? "decided" : "same";
  const states = [regularState, leaveState, overtimeState];
  const anyPending = states.includes("pending");
  const anyDecided = states.includes("decided");

  const flat = [
    regularState === "same" ? ([L("App::FrontlineWorkbench:Regular"), tenth(cell?.regular.system ?? cell?.regular.clerk)] as const) : null,
    leaveState === "same" ? ([L("App::FrontlineWorkbench:Leave"), leaveText(L, row?.day, cell?.leave.system ?? 0)] as const) : null,
    overtimeState === "same"
      ? ([L("App::FrontlineWorkbench:Overtime"), overtimeRow ? tenth((overtimeRow.effectiveMinutes ?? 0) / 60) : tenth(cell?.overtime.system ?? cell?.overtime.clerk)] as const)
      : null,
  ].filter((x): x is readonly [string, string] => x !== null);

  return (
    <>
      <SheetHeader className="gap-1 px-4 pt-5 pr-12 pb-4">
        <SheetTitle className="tabular-nums">
          {name} · {target.date} {L(WEEKDAY_KEYS[dayOfWeek(target.date)])}
        </SheetTitle>
        <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
          <SheetDescription>{subtitle.join(" · ")}</SheetDescription>
          {props.onOpenPerson ? (
            <button
              type="button"
              className="inline-flex items-center text-sm whitespace-nowrap text-muted-foreground hover:text-foreground"
              onClick={() => {
                props.onOpenPerson?.(target.employeeId);
                props.onClose();
              }}
            >
              {L("App::FrontlineWorkbench:PersonDetail")}
              <ChevronRight width={14} height={14} />
            </button>
          ) : (
            <Link
              to="/periods/$code/frontline/$employeeId"
              params={{ code, employeeId: target.employeeId }}
              className="inline-flex items-center text-sm whitespace-nowrap text-muted-foreground hover:text-foreground"
            >
              {L("App::FrontlineWorkbench:PersonDetail")}
              <ChevronRight width={14} height={14} />
            </Link>
          )}
        </div>
      </SheetHeader>

      <div className="flex flex-1 flex-col gap-3 overflow-y-auto px-4 pb-4">
        {!overtimeKnown && overtimeQuery.isError ? (
          <LoadFailed text={L("App::FrontlineDay:OvertimeLoadFailed")} busy={overtimeQuery.isFetching} onRetry={() => void overtimeQuery.refetch()} />
        ) : null}
        {anyPending || !cell || !overtimeKnown ? null : (
          <div
            className={cn(
              "rounded-lg px-3 py-2 text-sm font-semibold",
              anyDecided ? TONE_BAND.info : !row && !overtimeRow ? TONE_BAND.neutral : TONE_BAND.success,
              anyDecided ? TONE_TEXT.info : !row && !overtimeRow ? TONE_TEXT.neutral : TONE_TEXT.success,
            )}
          >
            {L(anyDecided ? "App::FrontlineDay:AllDecided" : !row && !overtimeRow ? "App::FrontlineWorkbench:NoClerkDay" : "App::FrontlineDay:AllAgree")}
          </div>
        )}

        {row && cell && regularState !== "same" ? (
          <RegularItem code={code} row={row} cell={cell} day={day} state={regularState} result={result} onResultChange={props.onResultChange} onMakeup={() => props.onCorrect(target)} />
        ) : null}
        {row && cell && leaveState !== "same" ? (
          <LeaveItem code={code} row={row} cell={cell} state={leaveState} result={result} onResultChange={props.onResultChange} />
        ) : null}
        {overtimeRow && overtimeState !== "same" ? <OvertimeItem code={code} row={overtimeRow} state={overtimeState} unpaired={unpaired} /> : null}

        {cell && flat.length > 0 ? (
          <div className="flex flex-wrap items-center gap-x-4 gap-y-1 rounded-lg border bg-card px-3 py-2 text-sm text-muted-foreground tabular-nums">
            {flat.map(([label, value]) => (
              <span key={label}>
                {label} <span className="font-medium text-foreground">{value}</span>
              </span>
            ))}
            <span className="ml-auto text-xs">{L("App::FrontlineDay:Agree")}</span>
          </div>
        ) : null}

        <div className="space-y-2 rounded-lg border bg-card px-3 py-2.5">
          <div className="flex items-center justify-between gap-2">
            <span className="text-sm font-semibold">{L("App::FrontlineDay:Punches")}</span>
            {canDecide ? (
              <Button size="sm" variant="ghost" className="h-7 px-2" onClick={() => props.onCorrect(target)}>
                <Wrench width={14} height={14} />
                {L("App::Frontline:CorrectSystem")}
              </Button>
            ) : null}
          </div>
          {day ? (
            <PlanVsActual day={day} omitWhenEmpty extra={overtimeColumn} />
          ) : employee.isError ? (
            <LoadFailed text={L("App::FrontlineDay:PunchesLoadFailed")} busy={employee.isFetching} onRetry={() => void employee.refetch()} />
          ) : (
            <Skeleton className="h-20 w-full" />
          )}
          {day && (day.punches ?? []).length === 0 ? <NearbyDays date={target.date} days={employee.data?.days ?? []} /> : null}
          {row ? (
            <p className="text-xs text-muted-foreground">
              {L("App::FrontlineDay:ClerkLine", "")}
              <span className="font-medium text-foreground">
                <TheirCell row={row} />
              </span>{" "}
              · {row.source}
              {row.day.decisionStale ? (
                <StatusBadge status="warning" className="ml-1.5">
                  {L("App::Frontline:Stale")}
                </StatusBadge>
              ) : null}
            </p>
          ) : null}
        </div>

        {day ? (
          <DayEvidence day={day} showOvertime={periodShowsOvertime(employee.data?.summary, employee.data?.days ?? [])} hideResults hidePlan />
        ) : null}
      </div>

      <SheetFooter className="flex-row items-center justify-between gap-2 border-t px-4 py-3">
        <Button
          size="sm"
          variant="outline"
          disabled={!adjacent.prev}
          onClick={() => adjacent.prev && props.onNavigate({ employeeId: target.employeeId, date: adjacent.prev })}
        >
          <ChevronLeft width={14} height={14} />
          {L("App::FrontlineWorkbench:PrevPending")}
        </Button>
        <span className="text-xs text-muted-foreground">{overtimeKnown ? L("App::FrontlineWorkbench:PendingLeft", pendingLeft) : null}</span>
        <Button
          size="sm"
          // 这天已经没有要定的了，下一步就是往下走
          variant={cell && overtimeKnown && cell.state !== "pending" && adjacent.next ? "default" : "outline"}
          disabled={!adjacent.next}
          onClick={() => adjacent.next && props.onNavigate({ employeeId: target.employeeId, date: adjacent.next })}
        >
          {L("App::FrontlineWorkbench:NextPending")}
          <ChevronRight width={14} height={14} />
        </Button>
      </SheetFooter>
    </>
  );
}

type Localize = ReturnType<typeof useLocalization>;

const tenth = (h: number | null | undefined) => (h == null ? "—" : h.toFixed(1));

/** 系统这天记的假：假别加小时，多条用顿号；没有写「不记假」。 */
function leaveText(L: Localize, day: Day | undefined, systemHours: number): string {
  const names = (day?.ourLeaves ?? []).filter((l) => (l.minutes ?? 0) > 0).map((l) => L(LEAVE_TYPE_KEYS[l.leaveType ?? -1] ?? String(l.leaveType)));
  return names.length > 0 ? `${names.join("、")} ${tenth(systemHours)}` : L("App::FrontlineDay:NoLeave");
}

/** 一项一个框：项目、状态、一个短语说差在哪，右边月报记几；下面是各方的单选格与次要动作。 */
function ItemBox(props: { title: string; state: LineState; gap?: string; counted: string; children: ReactNode }) {
  const L = useLocalization();
  const pending = props.state === "pending";
  return (
    <div className={cn("space-y-2.5 rounded-lg border bg-card px-3 py-2.5", pending && "border-status-warning/60")}>
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-semibold">{props.title}</span>
        <StatusBadge status={pending ? "warning" : "info"}>{L(pending ? "App::FrontlineDay:Pending" : "App::FrontlineDay:Decided")}</StatusBadge>
        {props.gap ? <span className="text-[13px] font-semibold text-status-warning tabular-nums">{props.gap}</span> : null}
        <span className="ml-auto text-xs text-muted-foreground tabular-nums">
          {L(pending ? "App::FrontlineDay:Provisional" : "App::FrontlineDay:Counted")} <span className="font-semibold text-foreground">{props.counted}</span>
        </span>
      </div>
      {props.children}
    </div>
  );
}

type Tile = { key: string; label: string; value: string; delta?: string; sub?: string; subTone?: "warning" | "error"; disabled?: boolean; selected?: boolean };

/**
 * 每一方一个单选格：谁、数、这个数从哪来；系统放第一格，不预选。
 * 数字都用正文色，不给任何一方上色，免得像推荐；差多少用灰字。
 */
function SourceTiles(props: { tiles: Tile[]; busy?: boolean; readOnly?: boolean; onPick: (key: string) => void }) {
  return (
    <div role="radiogroup" className="grid gap-2" style={{ gridTemplateColumns: `repeat(${props.tiles.length}, minmax(0, 1fr))` }}>
      {props.tiles.map((tile) => {
        const content = (
          <>
            <span className="flex items-center justify-between text-xs text-muted-foreground">
              {tile.label}
              {tile.disabled ? null : (
                <span
                  aria-hidden
                  className={cn("size-3.5 shrink-0 rounded-full border-[1.5px] border-border", tile.selected && "border-4 border-primary")}
                />
              )}
            </span>
            <span className="flex flex-wrap items-baseline gap-1.5">
              <span className={cn("text-lg leading-tight font-semibold tabular-nums", tile.disabled && "text-muted-foreground")}>{tile.value}</span>
              {tile.delta ? <span className="text-xs text-muted-foreground tabular-nums">{tile.delta}</span> : null}
            </span>
            <span
              title={tile.sub}
              className={cn(
                "line-clamp-2 text-[11.5px] text-muted-foreground",
                tile.subTone === "warning" && "text-status-warning",
                tile.subTone === "error" && "text-status-error",
              )}
            >
              {tile.sub}
            </span>
          </>
        );
        return tile.disabled || props.readOnly ? (
          <div
            key={tile.key}
            aria-disabled={tile.disabled || undefined}
            className={cn(
              "flex min-w-0 flex-col gap-0.5 rounded-lg border px-2.5 py-2",
              tile.disabled ? "border-dashed" : "bg-card",
              tile.selected && "border-primary bg-primary/10",
            )}
          >
            {content}
          </div>
        ) : (
          <button
            key={tile.key}
            type="button"
            role="radio"
            aria-checked={tile.selected === true}
            disabled={props.busy}
            onClick={() => (tile.selected ? undefined : props.onPick(tile.key))}
            className={cn(
              "flex min-w-0 flex-col gap-0.5 rounded-lg border bg-card px-2.5 py-2 text-left shadow-xs transition-colors hover:border-muted-foreground focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none disabled:opacity-60",
              tile.selected && "border-primary bg-primary/10 hover:border-primary",
            )}
          >
            {content}
          </button>
        );
      })}
    </div>
  );
}

/** 框底一行：定过写谁、何时、定为什么并可撤销；没定写提示。右边放次要动作。 */
function ItemFoot(props: { decided: string | null; onUndo?: () => void; busy?: boolean; children?: ReactNode }) {
  const L = useLocalization();
  return (
    <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
      {props.decided ? (
        <>
          <span className="tabular-nums">{props.decided}</span>
          {props.onUndo ? (
            <Button size="sm" variant="ghost" className="h-6 px-1.5 text-xs" disabled={props.busy} onClick={props.onUndo}>
              <Undo2 width={14} height={14} />
              {L("App::OvertimeReview:Revoke")}
            </Button>
          ) : null}
        </>
      ) : (
        <span>{L("App::FrontlineDay:PickHint")}</span>
      )}
      <span className="ml-auto flex flex-wrap items-center gap-2">{props.children}</span>
    </div>
  );
}

const SECONDARY_LINK = "inline-flex items-center text-xs text-muted-foreground hover:text-foreground";

type FrontlineItemProps = {
  code: string;
  row: DayRow;
  cell: CalendarCell;
  state: LineState;
  result: Result | null | undefined;
  onResultChange: (r: Result) => void;
};

/** 正班、请假（没开加班核对时还有加班）共用一天一个「以系统 / 以文员」：哪一框点都定的是这一天。 */
function useFrontlineChoice(props: FrontlineItemProps) {
  const L = useLocalization();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const canRevoke = usePermission(AttendancePermissions.Corrections.Revoke);
  const decisions = useDecisionActions(props.code, props.result ?? {}, props.onResultChange);
  const decision = props.row.day.decision ?? DECISION.None;
  const decided = decision !== DECISION.None;
  const canUseClerk = props.row.day.canUseClerk === true || decision === DECISION.UseClerk;
  const unavailable = clerkUnavailableKey(props.row.day);
  return {
    decision,
    canUseClerk,
    clerkUnavailable: unavailable ? L(unavailable) : undefined,
    readOnly: !canDecide,
    busy: decisions.busy,
    pick: (key: string) => void decisions.submit([props.row], key === "clerk" ? DECISION.UseClerk : DECISION.KeepSystem),
    decidedText: decided
      ? L("App::FrontlineDay:DecidedAs", L(decision === DECISION.UseClerk ? "App::Frontline:StateUseClerk" : "App::Frontline:StateKeepSystem"))
      : null,
    undo: canRevoke && decided ? () => void decisions.undo([props.row]) : undefined,
  };
}

function RegularItem(props: FrontlineItemProps & { day?: DayDto; onMakeup: () => void }) {
  const L = useLocalization();
  const choice = useFrontlineChoice(props);
  const why = useFrontlineWhy(props.row, props.cell, props.day);
  const { clerk, system } = props.cell.regular;
  const delta = clerk != null && system != null ? Math.round((system - clerk) * 10) / 10 : 0;
  const facts = systemFacts(props.row.day);
  const missingPunch = facts.some((f) => f.kind === "missingCheckIn" || f.kind === "missingCheckOut" || f.kind === "noPunch" || f.kind === "absent");
  return (
    <ItemBox
      title={L("App::FrontlineWorkbench:Regular")}
      state={props.state}
      gap={delta === 0 ? undefined : L(delta > 0 ? "App::FrontlineDay:SystemMore" : "App::FrontlineDay:SystemLess", Math.abs(delta).toFixed(1))}
      counted={tenth(choice.decision === DECISION.UseClerk ? clerk : system)}
    >
      <SourceTiles
        busy={choice.busy}
        readOnly={choice.readOnly}
        onPick={choice.pick}
        tiles={[
          {
            key: "system",
            label: L("App::OvertimeThreeWay:SourceSystem"),
            value: tenth(system),
            delta: delta === 0 ? undefined : L(delta > 0 ? "App::FrontlineSummary:More" : "App::FrontlineSummary:Less", Math.abs(delta).toFixed(1)),
            sub: why.join("，"),
            subTone: "warning",
            selected: choice.decision === DECISION.KeepSystem,
          },
          {
            key: "clerk",
            label: L("App::OvertimeThreeWay:SourceClerk"),
            value: tenth(clerk),
            sub: choice.canUseClerk ? L("App::FrontlineDay:ClerkSheet") : choice.clerkUnavailable,
            disabled: !choice.canUseClerk,
            selected: choice.decision === DECISION.UseClerk,
          },
        ]}
      />
      <ItemFoot decided={choice.decidedText} onUndo={choice.undo} busy={choice.busy}>
        {missingPunch && props.state === "pending" && !choice.readOnly ? (
          <button type="button" className={SECONDARY_LINK} onClick={props.onMakeup}>
            {L("App::FrontlineDay:GoMakeup")}
            <ChevronRight width={14} height={14} />
          </button>
        ) : null}
      </ItemFoot>
    </ItemBox>
  );
}

function LeaveItem(props: FrontlineItemProps) {
  const L = useLocalization();
  const choice = useFrontlineChoice(props);
  const kind = props.cell.lines.leave.kind;
  const issues = props.row.day.issues ?? 0;
  const gap =
    kind === "slipMissing"
      ? L("App::FrontlineDay:NoSlip")
      : kind === "clerkMissing"
        ? L("App::FrontlineDay:ClerkMissed")
        : (issues & DAY_ISSUE.LeaveDuration) !== 0
          ? L("App::FrontlineDay:LeaveDuration")
          : L("App::FrontlineDay:LeaveType");
  const systemHours = props.cell.leave.system;
  const system = systemHours > 0 ? leaveText(L, props.row.day, systemHours) : L("App::FrontlineDay:NoLeaveSlip");
  const clerk = props.cell.leave.clerk ?? L("App::FrontlineDay:NoLeave");
  return (
    <ItemBox title={L("App::FrontlineWorkbench:Leave")} state={props.state} gap={gap} counted={choice.decision === DECISION.UseClerk ? clerk : system}>
      <SourceTiles
        busy={choice.busy}
        readOnly={choice.readOnly}
        onPick={choice.pick}
        tiles={[
          {
            key: "system",
            label: L("App::OvertimeThreeWay:SourceSystem"),
            value: system,
            sub: L(systemHours > 0 ? "App::FrontlineDay:Approval" : "App::FrontlineDay:NoApproval"),
            subTone: systemHours > 0 ? undefined : "warning",
            selected: choice.decision === DECISION.KeepSystem,
          },
          {
            key: "clerk",
            label: L("App::OvertimeThreeWay:SourceClerk"),
            value: clerk,
            sub: !choice.canUseClerk
              ? choice.clerkUnavailable
              : props.cell.leave.clerk
                ? L("App::FrontlineDay:ClerkSheet")
                : L("App::FrontlineDay:ClerkNotRecorded"),
            disabled: !choice.canUseClerk,
            selected: choice.decision === DECISION.UseClerk,
          },
        ]}
      />
      <ItemFoot decided={choice.decidedText} onUndo={choice.undo} busy={choice.busy}>
        {kind === "slipMissing" ? (
          <span className="inline-flex items-center gap-1">
            {L("App::FrontlineDay:ChaseListed")}
            <a className={SECONDARY_LINK} href={frontlineWorkbenchExportUrl(props.code, "leave-chase", readCompareItems())}>
              {L("App::FrontlineDay:ExportChase")}
              <ChevronRight width={14} height={14} />
            </a>
          </span>
        ) : null}
      </ItemFoot>
    </ItemBox>
  );
}

const BASIS_OF: Record<OvertimeSource, 0 | 1 | 3> = { system: 0, request: 1, clerk: 3 };
const SOURCE_KEYS = MONTH_SOURCE_KEYS;

/** 加班一项：系统、申请、文员三格（系统在前），都不对时直接输入时数；定过写谁何时定为几并可撤销。 */
function OvertimeItem(props: { code: string; row: OvertimeRow; state: LineState; unpaired: number }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const resolve = usePostApiAttendancePeriodsCodeOvertimeReviewsResolve();
  const revoke = usePostApiAttendancePeriodsCodeOvertimeReviewsRevoke();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const canRevoke = usePermission(AttendancePermissions.Corrections.Revoke);
  const { code, row } = props;
  const [manualText, setManualText] = useState(row.basis === OVERTIME_BASIS.Manual ? tenth((row.effectiveMinutes ?? 0) / 60) : "");
  const key = { employeeId: row.employeeId ?? "", date: row.date?.slice(0, 10) ?? "" };
  const busy = resolve.isPending || revoke.isPending;
  const sources = overtimeSources(row);
  const odd = overtimeOddOne(row);
  const threeWay = row.threeWay ?? OVERTIME_THREE_WAY.Agreed;
  const decided = row.confirmed === true && row.basis != null;
  const hoursOf = (m: number | null | undefined) => tenth(m == null ? null : m / 60);

  const save = async (data: { basis: 0 | 1 | 2 | 3; manualMinutes?: number }) => {
    try {
      await resolve.mutateAsync({ code, data: { days: [key], ...data } });
      toast.success(L("App::OvertimeReview:ResolvedToast", 1));
      await refreshFrontline(queryClient, code);
    } catch (error) {
      showError(error);
    }
  };
  const undo = async () => {
    try {
      await revoke.mutateAsync({ code, data: { days: [key] } });
      toast.success(L("App::OvertimeReview:RevokedToast"));
      await refreshFrontline(queryClient, code);
    } catch (error) {
      showError(error);
    }
  };
  const manualMinutes = parseOvertimeHours(manualText);
  const saveManual = () => (manualMinutes === undefined ? undefined : void save({ basis: OVERTIME_BASIS.Manual, manualMinutes }));

  const gap =
    props.unpaired > 0
      ? L("App::FrontlineWorkbench:OvertimeMayUndercount")
      : odd
        ? L(odd.minutes > 0 ? "App::OvertimeThreeWay:OddMore" : "App::OvertimeThreeWay:OddLess", L(SOURCE_KEYS[odd.source]), hoursOf(Math.abs(odd.minutes)))
        : threeWay === OVERTIME_THREE_WAY.Unrequested
          ? L("App::OvertimeThreeWay:Unrequested")
          : threeWay === OVERTIME_THREE_WAY.AllDiffer
            ? L("App::FrontlineDay:AllDiffer")
            : undefined;
  const span = requestSpan(row.requestedStartTime, row.requestedEndTime);
  const first = punchClock(row.firstPunchLocal, row.date)?.clock;
  const last = punchClock(row.lastPunchLocal, row.date)?.clock;
  const from = row.overtimeWholeDay ? first : (timeOfDay(row.overtimeStartTime)?.clock ?? first);
  const subs: Record<OvertimeSource, Pick<Tile, "sub" | "subTone">> = {
    system: last ? { sub: L("App::FrontlineDay:PunchSpan", from ?? "", last) } : { sub: L("App::FrontlineDay:NoPunchDay"), subTone: "error" },
    request: span ? { sub: `${span.start}–${span.end}` } : { sub: L("App::FrontlineDay:NoRequestSlip") },
    clerk: { sub: sources.clerk == null ? L("App::FrontlineDay:ClerkNotRecorded") : L("App::FrontlineDay:ClerkSheet") },
  };
  const tiles: Tile[] = SOURCE_ORDER.map((source) => ({
    key: source,
    label: L(SOURCE_KEYS[source]),
    value: hoursOf(sources[source]),
    delta: odd?.source === source ? L(odd.minutes > 0 ? "App::FrontlineSummary:More" : "App::FrontlineSummary:Less", hoursOf(Math.abs(odd.minutes))) : undefined,
    disabled: sources[source] == null,
    selected: decided && row.basis === BASIS_OF[source],
    ...subs[source],
  }));
  const decidedText = decided
    ? [
        row.decidedByName,
        row.decidedAt ? formatInstant(row.decidedAt, timeZone) : undefined,
        L("App::FrontlineDay:DecidedAs", row.basis === OVERTIME_BASIS.Manual ? `${L("App::OvertimeReview:ManualShort")} ${hoursOf(row.effectiveMinutes)}` : L(BASIS_KEYS[row.basis ?? 0])),
      ]
        .filter(Boolean)
        .join(" · ")
    : null;

  return (
    <ItemBox title={L("App::FrontlineWorkbench:Overtime")} state={props.state} gap={gap} counted={hoursOf(row.effectiveMinutes ?? 0)}>
      <SourceTiles tiles={tiles} busy={busy} readOnly={!canDecide} onPick={(source) => void save({ basis: BASIS_OF[source as OvertimeSource] })} />
      <ItemFoot decided={decidedText} onUndo={canRevoke && decided ? () => void undo() : undefined} busy={busy}>
        {canDecide ? (
          <form
            className="flex items-center gap-1.5"
            onSubmit={(event) => {
              event.preventDefault();
              saveManual();
            }}
          >
            <label htmlFor={`manual-${key.date}`}>{L("App::FrontlineDay:ManualLabel")}</label>
            <Input
              id={`manual-${key.date}`}
              type="number"
              inputMode="decimal"
              min={0}
              max={24}
              step="any"
              placeholder="0.0"
              value={manualText}
              aria-invalid={manualText !== "" && manualMinutes === undefined ? true : undefined}
              title={L("App::OvertimeReview:ManualInvalid")}
              onChange={(event) => setManualText(event.target.value)}
              className="h-7 w-18 px-2 text-sm tabular-nums"
            />
            <span>{L("App::FrontlineDay:HoursUnit")}</span>
            <Button type="submit" size="sm" variant="outline" className="h-7 px-2.5 text-xs" disabled={busy || manualMinutes === undefined}>
              {L("App::FrontlineDay:SetAs")}
            </Button>
          </form>
        ) : null}
      </ItemFoot>
    </ItemBox>
  );
}

/**
 * 应到应走表右边的加班列：上面写申请时段，下面写打卡从起算到末卡，
 * 末卡与申请结束差多少照实写（早走 / 超出申请），不设阈值、不标色；再下面写实际分钟折成的小时。
 */
function useOvertimeColumn(row: OvertimeRow | undefined): PlanExtraColumn | undefined {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  if (!row) return undefined;
  const span = requestSpan(row.requestedStartTime, row.requestedEndTime);
  const first = punchClock(row.firstPunchLocal, row.date);
  const last = punchClock(row.lastPunchLocal, row.date);
  const nextDay = L("App::NextDay");
  const clock = (p: { clock: string; nextDay: boolean } | undefined) => (p ? `${p.nextDay ? nextDay : ""}${p.clock}` : "");
  const from = row.overtimeWholeDay ? clock(first) : (timeOfDay(row.overtimeStartTime)?.clock ?? clock(first));
  const gap = overtimeEndGap(row);
  return {
    expected: span
      ? L("App::FrontlineDay:OvertimeRequest", span.start, `${span.nextDay ? nextDay : ""}${span.end}`)
      : L("App::FrontlineDay:OvertimeNoRequest"),
    expectedTone: span ? undefined : "warning",
    actual: last ? `${from}–${clock(last)}` : L("App::FrontlineDay:NoPunch"),
    actualTone: last ? undefined : "error",
    note:
      gap == null || gap === 0
        ? undefined
        : L(gap < 0 ? "App::FrontlineDay:EarlyLeave" : "App::FrontlineDay:OverRequest", formatDuration(Math.abs(gap))),
    sub:
      row.measuredMinutes != null
        ? L("App::FrontlineDay:MinutesToHours", row.measuredMinutes, tenth((row.systemMinutes ?? 0) / 60))
        : undefined,
  };
}

/** 当天一张卡都没有时，把前后一天的卡按天摆出来，看这天到底来没来、卡是不是打到隔壁天去了。 */
function NearbyDays(props: { date: string; days: DayDto[] }) {
  const L = useLocalization();
  const shift = (n: number) => {
    const t = new Date(`${props.date}T00:00:00Z`);
    t.setUTCDate(t.getUTCDate() + n);
    return t.toISOString().slice(0, 10);
  };
  const rows = [shift(-1), props.date, shift(1)].map((date) => ({
    date,
    punches: date === props.date ? [] : (props.days.find((d) => d.date === date)?.punches ?? []),
  }));
  return (
    <div className="space-y-1">
      {rows.map((r) => (
        <div
          key={r.date}
          className={cn("flex flex-wrap items-center gap-1.5 rounded-md px-2 py-1 text-xs tabular-nums", r.date === props.date && "bg-status-error/10")}
        >
          <span className={cn("w-24 text-muted-foreground", r.date === props.date && "font-semibold text-foreground")}>
            {r.date.slice(5)} {L(WEEKDAY_KEYS[dayOfWeek(r.date)])}
          </span>
          {r.punches.length > 0 ? (
            <ul className="flex flex-wrap gap-1.5">
              {r.punches.map((punch) => (
                <PunchChip key={punch.id} punch={punch} />
              ))}
            </ul>
          ) : (
            <span className="text-status-error">{L("App::FrontlineDay:NoPunch")}</span>
          )}
        </div>
      ))}
    </div>
  );
}

const FACT_DETAIL_KEYS: Partial<Record<SystemFact["kind"], string>> = {
  late: "App::DayIssueDetail:Late",
  earlyLeave: "App::DayIssueDetail:EarlyLeave",
  missingCheckIn: "App::DayIssueDetail:MissingCheckIn",
  missingCheckOut: "App::DayIssueDetail:MissingCheckOut",
};

/**
 * 正班与假勤为什么差：系统这天记了什么。分钟数对得上差值时它们就是原因；
 * 对不上时另加一句，不让 HR 把无关的迟到当成差异的解释。
 */
function useFrontlineWhy(row: DayRow, cell: CalendarCell, day: DayDto | undefined): string[] {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const props = { row, cell, day };
  const d = props.row.day;
  const issues = d.issues ?? 0;
  const facts = systemFacts(d);
  const located = props.day ? dayIssues(props.day) : [];
  // 是哪一段、应到几点实到几点，取日明细里按段定位的那份；日明细还没到时只说记了什么
  const detail = (kind: SystemFact["kind"]) => {
    const key = FACT_DETAIL_KEYS[kind];
    if (!key) return "";
    const parts = located
      .filter((issue) => issue.kind === kind && issue.expectedLocal)
      .map((issue) =>
        issue.actualLocal ? L(key, clockOf(issue.expectedLocal), clockOf(issue.actualLocal)) : L(key, clockOf(issue.expectedLocal)),
      );
    return parts.length > 0 ? `：${parts.join("；")}` : "";
  };
  const text = (fact: SystemFact): string => {
    switch (fact.kind) {
      case "noSchedule":
        return L("App::FrontlineWorkbench:FactNoSchedule");
      case "offDay":
        return L("App::FrontlineWorkbench:FactOffDay", L(DAY_KIND_KEYS[fact.dayKind] ?? String(fact.dayKind)));
      case "mismatchPending":
        return L("App::FrontlineWorkbench:FactMismatchPending");
      case "late":
        return L("App::FrontlineWorkbench:FactLate", formatDuration(fact.minutes)) + detail("late");
      case "earlyLeave":
        return L("App::FrontlineWorkbench:FactEarlyLeave", formatDuration(fact.minutes)) + detail("earlyLeave");
      case "missingCheckIn":
        return L("App::FrontlineWorkbench:FactMissingCheckIn") + detail("missingCheckIn");
      case "missingCheckOut":
        return L("App::FrontlineWorkbench:FactMissingCheckOut") + detail("missingCheckOut");
      case "absent":
        return L("App::FrontlineWorkbench:FactAbsent", formatDuration(fact.minutes));
      case "noPunch":
        return L("App::FrontlineWorkbench:FactNoPunch");
      case "leave":
        return L(
          "App::FrontlineWorkbench:FactLeave",
          L(LEAVE_TYPE_KEYS[fact.leaveType ?? -1] ?? String(fact.leaveType)),
          hours(fact.minutes / 60),
        );
    }
  };
  const lines = facts.map(text);
  if (leaveSlipMissing(d)) lines.push(L("App::FrontlineWorkbench:FactNoLeaveSlip"));
  if ((issues & DAY_ISSUE.Hours) !== 0 && regularGapUnexplained(d, facts)) {
    const gap = Math.abs((d.theirHours ?? 0) - (d.ourHours ?? 0));
    lines.push(L(facts.length > 0 ? "App::FrontlineWorkbench:FactNotExplained" : "App::FrontlineWorkbench:FactNone", hours(gap)));
  }
  return lines;
}

