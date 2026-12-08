import { useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { keepPreviousData, useQueryClient } from "@tanstack/react-query";
import { ChevronDown, ChevronRight, Download, Pencil, TriangleAlert } from "lucide-react";
import { createContext, Fragment, useContext, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  useGetApiAttendancePeriodsCodeOvertimeReviews,
  usePostApiAttendancePeriodsCodeOvertimeReviewsResolve,
  usePostApiAttendancePeriodsCodeOvertimeReviewsResolveFiltered,
  usePostApiAttendancePeriodsCodeOvertimeReviewsRevoke,
} from "@/api/endpoints/overtime-review/overtime-review";
import type {
  GetApiAttendancePeriodsCodeOvertimeReviewsParams,
  JcStackAttendanceSettlementOvertimeReviewDto as OvertimeReviewDto,
  JcStackAttendanceSettlementOvertimeReviewGroupDto as GroupTotals,
} from "@/api/models";
import type { AbpTableSource } from "@/components/abp/crud/abp-table-source";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { ABOVE_CELL_TRIGGER, CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { overtimeReviewExportUrl } from "@/components/attendance/download";
import { useDepartmentOptions } from "@/components/attendance/lookups";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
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
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import {
  leafDepartments,
  OVERTIME_BASIS,
  parseOvertimeHours,
  punchClock,
  requestSpan,
  scopeParams,
  timeOfDay,
  withGroupRows,
} from "@/routes/_layout/_authed/periods/$code/-overtime-review";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { COMPARE_DENSITY, DayDateCell, DecisionSegment, EmployeeLink, ExpandCollapseButton, useGroupOpen } from "@/routes/_layout/_authed/periods/$code/frontline/-reconcile-parts";
import { GapLine } from "@/routes/_layout/_authed/periods/$code/frontline/-month-figure";
import { refreshFrontline } from "@/routes/_layout/_authed/periods/$code/frontline/-refresh";
import {
  majorityBasis,
  majoritySources,
  OVERTIME_STATES,
  OVERTIME_THREE_WAY,
  type OvertimeSource,
  overtimeChoices,
  overtimeGapMinutes,
  overtimeGapTotals,
  overtimeOddOne,
  overtimeSources,
  overtimeStateParams,
  tenthHours,
  threeWayOfState,
} from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";

/** 一人一天一行；勾选要跨页稳定，id 用「员工|日期」。按人分组时每人前面多一行合计，带 `group`。 */
type ReviewRow = OvertimeReviewDto & { id?: string; group?: GroupTotals; gaps?: ReturnType<typeof overtimeGapTotals> };

type DayKey = { employeeId: string; date: string };

function keyOf(row: ReviewRow): DayKey | undefined {
  return !row.group && row.employeeId && row.date ? { employeeId: row.employeeId, date: row.date.slice(0, 10) } : undefined;
}

/** 下拉筛选都用字符串：留空为全部，`pruneEmpty` 只剔 `""`。 */
function toParams(params: ListParams): GetApiAttendancePeriodsCodeOvertimeReviewsParams {
  return {
    ...overtimeStateParams(String(params.State ?? "")),
    ...scopeParams(String(params.Scope ?? "")),
    DepartmentId: params.DepartmentId ? String(params.DepartmentId) : undefined,
    IncludeSubDepartments: params.IncludeSubDepartments !== "0",
    Date: params.Date ? String(params.Date) : undefined,
    Filter: params.Filter ? String(params.Filter) : undefined,
    ByEmployee: params.Order === "employee",
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

/**
 * 自建数据源而不走 createCrudService：按人分组时后端按人分页，一页的行数（人 + 这些人的天）
 * 本来就多于 MaxResultCount，通用数据源会把它当成没分页报警。分页页数仍按 TotalCount（人数）算。
 */
function createReviewSource(code: string) {
  return function useReviewSource(params: ListParams): AbpTableSource<ReviewRow> {
    const query = useGetApiAttendancePeriodsCodeOvertimeReviews(code, toParams(params), { query: { placeholderData: keepPreviousData } });
    const items = useMemo((): ReviewRow[] => {
      const days: ReviewRow[] = (query.data?.items ?? []).map((row) => ({ ...row, id: `${row.employeeId}|${row.date?.slice(0, 10)}` }));
      return withGroupRows<ReviewRow, GroupTotals>(days, query.data?.groups, (group, first) => ({
        id: `group|${group.employeeId}`,
        group,
        gaps: overtimeGapTotals(days.filter((d) => d.employeeId === group.employeeId)),
        employeeId: group.employeeId,
        employeeName: first?.employeeName,
        weComAccount: first?.weComAccount,
        departmentName: first?.departmentName,
        payType: first?.payType,
      }));
    }, [query.data]);
    const totalCount = query.data?.totalCount ?? 0;
    return {
      listQuery: {
        data: query.data ? { items, totalCount } : undefined,
        isPending: query.isPending,
        isFetching: query.isFetching,
        isError: query.isError,
        refetch: () => void query.refetch(),
      },
      pageCount: Math.max(Math.ceil(totalCount / params.MaxResultCount), 1),
      totalCount,
      can: { create: false, update: false, delete: false },
      supportsFilter: true,
    };
  };
}

function useRefreshReviews(code: string) {
  const queryClient = useQueryClient();
  return () => refreshFrontline(queryClient, code);
}

/** 列定义在模块级，分组的展开状态、按人一次处理与手填对话框经 context 交给单元格。 */
type ReviewView = {
  code: string;
  openDay: (employeeId: string, date: string) => void;
  grouped: boolean;
  isOpen: (row: ReviewRow) => boolean;
  toggle: (row: ReviewRow) => void;
  resolvePerson: (row: ReviewRow, basis: number) => void;
  openManual: (row: ReviewRow) => void;
  busy: boolean;
};
const ReviewViewContext = createContext<ReviewView>({
  code: "",
  openDay: () => {},
  grouped: false,
  isOpen: () => true,
  toggle: () => {},
  resolvePerson: () => {},
  openManual: () => {},
  busy: false,
});

/** 人员：姓名点进个人详情，下面写账号与末级部门；合计行再带计薪方式。都分两行写：侧栏展开时一行写不下，「定为」会被挤出视野。 */
function EmployeeCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const view = useContext(ReviewViewContext);
  const { employeeId, employeeName, weComAccount, departmentName, payType, group } = props.row;
  if (view.grouped && !group) return null;
  const name = employeeId ? (
    <EmployeeLink employeeId={employeeId} name={employeeName} fill>
      <span className="font-medium">{employeeName}</span>
    </EmployeeLink>
  ) : (
    <span>{employeeName}</span>
  );
  const pay = payType !== undefined && payType !== null ? L(PAY_TYPE_KEYS[payType] ?? String(payType)) : "";
  const meta = [weComAccount, leafDepartments(departmentName), group ? pay : ""].filter(Boolean).join(" · ");
  if (!group) {
    return (
      <div className="whitespace-nowrap">
        <p className="flex items-center gap-0.5">
          {name}
          {employeeId ? <ChevronRight width={14} height={14} className="text-muted-foreground" aria-hidden /> : null}
        </p>
        {meta ? <p className="text-[11px] text-muted-foreground" title={departmentName ?? undefined}>{meta}</p> : null}
      </div>
    );
  }
  const open = view.isOpen(props.row);
  return (
    <div className="flex items-center gap-1 whitespace-nowrap">
      <button
        type="button"
        className={cn("rounded p-0.5 text-muted-foreground hover:bg-background", ABOVE_CELL_TRIGGER)}
        aria-label={L(open ? "App::OvertimeReview:Collapse" : "App::OvertimeReview:Expand")}
        aria-expanded={open}
        onClick={() => view.toggle(props.row)}
      >
        {open ? <ChevronDown width={14} height={14} /> : <ChevronRight width={14} height={14} />}
      </button>
      <div>
        <p className="flex items-center gap-0.5">
          {name}
          {employeeId ? <ChevronRight width={14} height={14} className="text-muted-foreground" aria-hidden /> : null}
        </p>
        {meta ? <p className="text-[11px] font-normal text-muted-foreground">{meta}</p> : null}
      </div>
    </div>
  );
}

function DateCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  if (props.row.group) return <span className="whitespace-nowrap text-muted-foreground tabular-nums">{L("App::OvertimeReview:Days", props.row.group.dayCount ?? 0)}</span>;
  const date = props.row.date?.slice(0, 10);
  if (!date) return null;
  return props.row.employeeId ? <DayDateCell employeeId={props.row.employeeId} date={date} /> : null;
}

/** 三方的数：写成一位小数的小时；两方一致时不同的那一方标出来。 */
function SourceFigure(props: { minutes: number | null; odd?: boolean; missing: string }) {
  if (props.minutes == null) return <span className="text-muted-foreground">{props.missing}</span>;
  return (
    <span className={cn("font-medium tabular-nums", props.odd && "rounded bg-status-warning/15 px-1 font-semibold text-status-warning")}>
      {tenthHours(props.minutes)}
    </span>
  );
}

function ClerkCell(props: { row: ReviewRow }) {
  const { row } = props;
  if (row.group) return <SourceFigure minutes={row.group.clerkMinutes ?? null} missing="—" />;
  return <SourceFigure minutes={overtimeSources(row).clerk} odd={overtimeOddOne(row)?.source === "clerk"} missing="—" />;
}

/** 申请的数，申请时段写在下面；岗位、产出与备注放进悬停提示。 */
function RequestCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const { row } = props;
  if (row.group) return <SourceFigure minutes={(row.group.requestedMinutes ?? 0) > 0 ? (row.group.requestedMinutes ?? 0) : null} missing="—" />;
  const span = requestSpan(row.requestedStartTime, row.requestedEndTime);
  const notes = [row.position, row.output, row.remark].filter(Boolean).join(L("App::AdjustReasonSeparator"));
  return (
    <div className="whitespace-nowrap">
      <SourceFigure minutes={overtimeSources(row).request} odd={overtimeOddOne(row)?.source === "request"} missing={L("App::OvertimeThreeWay:NoRequestShort")} />
      {row.hasRequest && span ? (
        <p className="text-[11px] text-muted-foreground tabular-nums" title={notes || undefined}>
          {span.start}–{span.nextDay ? `${L("App::NextDay")} ` : ""}
          {span.end}
        </p>
      ) : null}
    </div>
  );
}

/** 打卡算出的数，起算时刻写在下面、实际时长在悬停提示；休息日有卡没配成对时加警示，这个数可能偏少。 */
function SystemCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const { row } = props;
  if (row.group) return <SourceFigure minutes={row.group.systemMinutes ?? 0} missing="—" />;
  const unpaired = row.unpairedPunchCount ?? 0;
  const start = timeOfDay(row.overtimeStartTime);
  const startText = row.overtimeWholeDay
    ? L("App::OvertimeThreeWay:WholeDay")
    : start
      ? L("App::OvertimeReview:StartAt", `${start.nextDay ? `${L("App::NextDay")} ` : ""}${start.clock}`)
      : null;
  return (
    <div className="whitespace-nowrap" title={row.measuredMinutes != null ? L("App::OvertimeThreeWay:MeasuredTitle", row.measuredMinutes) : undefined}>
      <span className="inline-flex items-center gap-1">
        {unpaired > 0 ? (
          <span className="text-status-warning" title={L("App::OvertimeReview:UnpairedPunches", unpaired)}>
            <TriangleAlert width={14} height={14} aria-label={L("App::OvertimeReview:UnpairedPunches", unpaired)} />
          </span>
        ) : null}
        <SourceFigure minutes={overtimeSources(row).system} odd={overtimeOddOne(row)?.source === "system"} missing="—" />
      </span>
      {startText ? <p className="text-[11px] text-muted-foreground">{startText}</p> : null}
    </div>
  );
}

function PunchText(props: { local: string | null | undefined; date: string | undefined }) {
  const L = useLocalization();
  const punch = punchClock(props.local, props.date);
  if (!punch) return <span>—</span>;
  const prefix = punch.nextDay ? `${L("App::NextDay")} ` : punch.monthDay ? `${punch.monthDay} ` : "";
  return <span>{prefix}{punch.clock}</span>;
}

function PunchesCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const { row } = props;
  if (row.group) return null;
  if (!row.firstPunchLocal && !row.lastPunchLocal) return <span className="whitespace-nowrap text-status-error">{L("App::OvertimeThreeWay:NoPunchDay")}</span>;
  return (
    <span className="whitespace-nowrap tabular-nums">
      <PunchText local={row.firstPunchLocal} date={row.date} /> – <PunchText local={row.lastPunchLocal} date={row.date} />
    </span>
  );
}

const SOURCE_KEYS: Record<OvertimeSource, string> = {
  clerk: "App::OvertimeThreeWay:SourceClerk",
  request: "App::OvertimeThreeWay:SourceRequest",
  system: "App::OvertimeThreeWay:SourceSystem",
};

/** 差在哪：一方不同写谁多谁少、另两方是几；各不相同写最多差几；无申请写文员与系统的关系。 */
function DiffCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const { row } = props;
  if (row.group) {
    const pending = row.group.pendingCount ?? 0;
    return pending > 0 ? (
      <div>
        <StatusBadge status="warning">{L("App::OvertimeReview:GroupPending", pending)}</StatusBadge>
        {row.gaps ? (
          <>
            <GapLine source="system" gap={row.gaps.system} />
            <GapLine source="request" gap={row.gaps.request} />
          </>
        ) : null}
      </div>
    ) : (
      <StatusBadge status="success">{L("App::OvertimeReview:GroupSettled")}</StatusBadge>
    );
  }
  const threeWay = row.threeWay ?? OVERTIME_THREE_WAY.Agreed;
  const sources = overtimeSources(row);
  const odd = overtimeOddOne(row);
  const line = (tone: "warning" | "error" | "muted", main: string, sub?: string) => (
    <div className="whitespace-nowrap text-xs">
      <p className={cn("font-semibold", tone === "warning" ? "text-status-warning" : tone === "error" ? "text-status-error" : "text-muted-foreground")}>{main}</p>
      {sub ? <p className="text-[11px] text-muted-foreground">{sub}</p> : null}
    </div>
  );
  if (threeWay === OVERTIME_THREE_WAY.Agreed) return <StatusBadge status="success">{L("App::OvertimeThreeWay:Agreed")}</StatusBadge>;
  if (odd)
    return line(
      "warning",
      L(odd.minutes > 0 ? "App::OvertimeThreeWay:OddMore" : "App::OvertimeThreeWay:OddLess", L(SOURCE_KEYS[odd.source]), tenthHours(Math.abs(odd.minutes))),
      L("App::OvertimeThreeWay:OthersAre", tenthHours(odd.majority)),
    );
  if (threeWay === OVERTIME_THREE_WAY.Unrequested) {
    const clerk = sources.clerk;
    const sub =
      clerk == null
        ? L("App::OvertimeThreeWay:OnlySystem")
        : Math.round(clerk / 6) === Math.round((sources.system ?? 0) / 6)
          ? L("App::OvertimeThreeWay:ClerkSystemSame")
          : L("App::OvertimeThreeWay:ClerkSystemGap", tenthHours(Math.abs(clerk - (sources.system ?? 0))));
    return line("muted", L("App::OvertimeThreeWay:Unrequested"), sub);
  }
  const gap = L("App::OvertimeThreeWay:AllDifferGap", tenthHours(overtimeGapMinutes(row)));
  return line("error", L("App::OvertimeThreeWay:AllDiffer"), sources.clerk == null ? `${gap}${L("App::AdjustReasonSeparator")}${L("App::OvertimeThreeWay:NoClerkSheet")}` : gap);
}

/** 计入月报的数，下面写它是怎么来的：已定、一致，或没定之前暂记系统数。 */
function CountedCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { row } = props;
  if (row.group) return <span className="font-medium tabular-nums">{tenthHours(row.group.effectiveMinutes ?? 0)}</span>;
  const decided = row.confirmed && row.basis != null;
  const note = decided
    ? L("App::OvertimeThreeWay:NoteDecided")
    : !row.pending
      ? L("App::OvertimeThreeWay:NoteAgreed")
      : L("App::OvertimeThreeWay:NoteSystem");
  return (
    <div className="whitespace-nowrap text-right">
      <p className="font-medium tabular-nums">{tenthHours(row.effectiveMinutes ?? 0)}</p>
      <p className="text-[11px] text-muted-foreground" title={decided ? `${row.decidedByName ?? ""} ${formatInstant(row.decidedAt, timeZone)}` : undefined}>
        {note}
      </p>
    </div>
  );
}

const MANUAL = "manual";

/** 人头行「照多数」的占位依据：不是后端的依据，提交时按三类各自的多数依据拆开。 */
const PERSON_MAJORITY = -1;
const ODD_ONE_OUT = [OVERTIME_THREE_WAY.RequestDiffers, OVERTIME_THREE_WAY.ClerkDiffers, OVERTIME_THREE_WAY.SystemDiffers] as const;

/**
 * 每天一组按钮，按钮上写时数、下面写是哪几方（同数的合成一个），最后是手填；已定的那项高亮，可撤销。
 * 不用核对的天不给按钮；没人定过的天不预选。
 */
function ActionsCell(props: { row: ReviewRow }) {
  const L = useLocalization();
  const view = useContext(ReviewViewContext);
  const { code } = view;
  const refresh = useRefreshReviews(code);
  const showBackendError = useBackendErrorToast();
  const resolve = usePostApiAttendancePeriodsCodeOvertimeReviewsResolve();
  const revoke = usePostApiAttendancePeriodsCodeOvertimeReviewsRevoke();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const canRevoke = usePermission(AttendancePermissions.Corrections.Revoke);
  const { row } = props;

  if (row.group) {
    if (!canDecide || !row.employeeId || (row.group.pendingCount ?? 0) === 0) return null;
    return (
      <DecisionSegment
        disabled={view.busy}
        options={[
          { value: String(OVERTIME_BASIS.System), label: L("App::Frontline:KeepSystemShort"), sub: L("App::All") },
          {
            value: String(PERSON_MAJORITY),
            label: L("App::OvertimeThreeWay:Majority"),
            sub: L("App::OvertimeThreeWay:OddOneOutDays"),
            disabled: (row.group.oddOneOutCount ?? 0) === 0,
            title: L("App::OvertimeThreeWay:MajorityTitle"),
          },
        ]}
        onSelect={(next) => view.resolvePerson(row, Number(next))}
      />
    );
  }

  const key = keyOf(row);
  if (!key) return null;
  const decided = row.confirmed && row.basis != null;
  if (!row.pending && !decided) return <span className="text-xs text-muted-foreground">{L("App::OvertimeReview:NoReviewNeeded")}</span>;
  const busy = view.busy || resolve.isPending || revoke.isPending;
  const choose = async (basis: number) => {
    try {
      await resolve.mutateAsync({ code, data: { days: [key], basis: basis as 0 | 1 | 3 } });
      toast.success(L("App::OvertimeReview:ResolvedToast", 1));
      await refresh();
    } catch (error) {
      showBackendError(error);
    }
  };
  const undo = async () => {
    try {
      await revoke.mutateAsync({ code, data: { days: [key] } });
      toast.success(L("App::OvertimeReview:RevokedToast"));
      await refresh();
    } catch (error) {
      showBackendError(error);
    }
  };

  const choices = overtimeChoices(row);
  const basisSources: Partial<Record<number, OvertimeSource>> = { [OVERTIME_BASIS.System]: "system", [OVERTIME_BASIS.Application]: "request", [OVERTIME_BASIS.Clerk]: "clerk" };
  const pressed = !decided
    ? undefined
    : row.basis === OVERTIME_BASIS.Manual
      ? MANUAL
      : choices.find((c) => c.sources.includes(basisSources[row.basis ?? -1] ?? "system"))?.basis.toString();
  return (
    <div className="flex items-center gap-1.5 whitespace-nowrap">
      {canDecide ? (
        <DecisionSegment
          value={pressed}
          disabled={busy}
          options={[
            ...choices.map((c) => ({
              value: String(c.basis),
              label: tenthHours(c.minutes),
              sub: c.sources.map((source) => L(SOURCE_KEYS[source])).join("·"),
              className: c.sources.length >= 2 ? MAJORITY_MARK : undefined,
            })),
            {
              value: MANUAL,
              label: row.basis === OVERTIME_BASIS.Manual ? tenthHours(row.effectiveMinutes ?? 0) : <Pencil width={14} height={14} aria-hidden />,
              sub: L("App::OvertimeThreeWay:Manual"),
            },
          ]}
          onSelect={(next) => (next === MANUAL ? view.openManual(row) : void choose(Number(next)))}
        />
      ) : null}
      {decided && canRevoke ? (
        <Button size="sm" variant="ghost" disabled={busy} onClick={undo}>
          {L("App::OvertimeReview:Revoke")}
        </Button>
      ) : null}
    </div>
  );
}

/** 两方一致的按钮：底边一道成功色细线，没选中时才显示。 */
const MAJORITY_MARK = "data-[state=off]:shadow-[inset_0_-2px_0_var(--color-status-success)]";

/** 手填这天计入的加班；工作台列表与一线核对抽屉共用。 */
export function ManualOvertimeDialog(props: { code: string; row: OvertimeReviewDto | null; onClose: () => void }) {
  const L = useLocalization();
  const { code } = props;
  const refresh = useRefreshReviews(code);
  const showBackendError = useBackendErrorToast();
  const resolve = usePostApiAttendancePeriodsCodeOvertimeReviewsResolve();
  const [text, setText] = useState("");
  const [invalid, setInvalid] = useState(false);
  const row = props.row;

  const close = () => {
    setText("");
    setInvalid(false);
    props.onClose();
  };
  const submit = async () => {
    const minutes = parseOvertimeHours(text);
    const key = row ? keyOf(row) : undefined;
    if (minutes === undefined || !key) {
      setInvalid(true);
      return;
    }
    try {
      await resolve.mutateAsync({ code, data: { days: [key], basis: OVERTIME_BASIS.Manual, manualMinutes: minutes } });
      toast.success(L("App::OvertimeReview:ResolvedToast", 1));
      close();
      await refresh();
    } catch (error) {
      showBackendError(error);
    }
  };

  return (
    <Dialog open={row !== null} onOpenChange={(open) => (!open && !resolve.isPending ? close() : undefined)}>
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>{L("App::OvertimeReview:ManualTitle")}</DialogTitle>
          <DialogDescription>
            {row?.employeeName} {row?.date?.slice(0, 10)}
          </DialogDescription>
        </DialogHeader>
        <form
          className="space-y-2"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          <Label htmlFor="overtime-manual-hours">{L("App::OvertimeReview:ManualHours")}</Label>
          <Input
            id="overtime-manual-hours"
            inputMode="decimal"
            value={text}
            aria-invalid={invalid || undefined}
            onChange={(event) => setText(event.target.value)}
          />
          {invalid ? <p className="text-sm text-destructive">{L("App::OvertimeReview:ManualInvalid")}</p> : null}
          <DialogFooter>
            <Button type="button" variant="outline" disabled={resolve.isPending} onClick={close}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={resolve.isPending}>
              {L("App::Save")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

/** 冻结表头：表格容器改成纵向滚动，表头粘在顶部，底色不透明以免行从下面透出来。 */
const STICKY_HEAD =
  "[&_[data-slot=table-container]]:max-h-[70vh] [&_[data-slot=table-container]]:overflow-auto [&_thead_th]:sticky [&_thead_th]:top-0 [&_thead_th]:z-[15] [&_thead_th]:bg-muted [&_thead_tr:nth-child(2)_th]:top-8";


/** 冻结员工列（有勾选框时连同勾选框）：横向滚到右边的打卡与申请时段时，仍看得到是谁。勾选框列实际渲染 32px。
 *  冻结格的底色用 inherit，跟着行走：合计行的底色与选中底色都不被盖掉。 */
function frozenColumns(selectable: boolean): string {
  const first = "[&_th:nth-child(1)]:sticky [&_th:nth-child(1)]:left-0 [&_th:nth-child(1)]:z-20 [&_td:nth-child(1)]:sticky [&_td:nth-child(1)]:left-0 [&_td:nth-child(1)]:z-[5] [&_td:nth-child(1)]:bg-inherit";
  if (!selectable) return first;
  return `${first} [&_th:nth-child(2)]:sticky [&_th:nth-child(2)]:left-8 [&_th:nth-child(2)]:z-20 [&_td:nth-child(2)]:sticky [&_td:nth-child(2)]:left-8 [&_td:nth-child(2)]:z-[5] [&_td:nth-child(2)]:bg-inherit`;
}

/** 冻结列的底色跟着行走（bg-inherit），所以行底色必须不透明：半透明的话，横向滚过去的日期、天数会从冻结列底下透出来。
 *  合计行里有带 aria-expanded 的展开钮，表格原语会给这种行半透明底（has-aria-expanded），要一并盖掉。 */
const GROUP_ROW = "bg-muted has-aria-expanded:bg-muted font-medium hover:bg-muted";
const DAY_ROW = "bg-card hover:bg-muted";

const col = createAbpColumns<ReviewRow>();
const SOURCE = { align: "right" as const, className: "min-w-20" };
const SOURCE_FIRST = { ...SOURCE, className: "min-w-20 border-l border-border" };
const SOURCE_LAST = { ...SOURCE, className: "min-w-20 border-r border-border" };

const COLUMNS: TableColumnDef<ReviewRow>[] = [
  col.display({ id: "employee", header: columnHeader("App::FrontlineWorkbench:Person"), meta: CELL_TRIGGER_META, cell: ({ row }) => <EmployeeCell row={row.original} /> }),
  col.display({ id: "date", header: columnHeader("App::OvertimeReview:Date"), meta: { className: "min-w-22" }, cell: ({ row }) => <DateCell row={row.original} /> }),
  col.display({ id: "punches", header: columnHeader("App::OvertimeReview:Punches"), cell: ({ row }) => <PunchesCell row={row.original} /> }),
  col.group({
    id: "sources",
    header: columnHeader("App::OvertimeThreeWay:Sources"),
    meta: { align: "center", className: "border-x border-border text-foreground" },
    columns: [
      col.display({ id: "system", header: columnHeader("App::OvertimeThreeWay:SourceSystem"), meta: SOURCE_FIRST, cell: ({ row }) => <SystemCell row={row.original} /> }),
      col.display({ id: "requested", header: columnHeader("App::OvertimeThreeWay:SourceRequest"), meta: SOURCE, cell: ({ row }) => <RequestCell row={row.original} /> }),
      col.display({ id: "clerk", header: columnHeader("App::OvertimeThreeWay:SourceClerk"), meta: SOURCE_LAST, cell: ({ row }) => <ClerkCell row={row.original} /> }),
    ],
  }),
  col.display({ id: "diff", header: columnHeader("App::OvertimeThreeWay:Diff"), meta: { className: "min-w-28" }, cell: ({ row }) => <DiffCell row={row.original} /> }),
  col.display({ id: "effective", header: columnHeader("App::OvertimeThreeWay:Counted"), meta: { align: "right", className: "min-w-20" }, cell: ({ row }) => <CountedCell row={row.original} /> }),
  col.display({ id: "actions", header: columnHeader("App::OvertimeThreeWay:Decide"), cell: ({ row }) => <ActionsCell row={row.original} /> }),
];

/** 合计行不能勾选：它代表一个人，按人一次处理走合计行上的按钮。 */
const TABLE_OPTIONS = { enableRowSelection: (row: { original: ReviewRow }) => !row.original.group };

const STATE_KEYS: Record<string, string> = {
  pending: "App::OvertimeReview:Pending",
  requestDiffers: "App::OvertimeThreeWay:RequestDiffers",
  clerkDiffers: "App::OvertimeThreeWay:ClerkDiffers",
  systemDiffers: "App::OvertimeThreeWay:SystemDiffers",
  allDiffer: "App::OvertimeThreeWay:AllDiffer",
  unrequested: "App::OvertimeThreeWay:Unrequested",
  agreed: "App::OvertimeThreeWay:Agreed",
  decided: "App::OvertimeThreeWay:Decided",
};

const STATE_DOT: Record<string, string> = {
  requestDiffers: "bg-status-warning",
  clerkDiffers: "bg-status-warning",
  systemDiffers: "bg-status-warning",
  allDiffer: "bg-status-error",
  unrequested: "bg-muted-foreground",
  agreed: "bg-status-success",
  decided: "bg-status-info",
};

/** 选了某一类时上方的一句提示：说这批天差在哪、多半为什么；无申请不给提示。 */
const SUGGEST_KEYS: Record<string, string> = {
  requestDiffers: "App::OvertimeThreeWay:SuggestRequestDiffers",
  clerkDiffers: "App::OvertimeThreeWay:SuggestClerkDiffers",
  systemDiffers: "App::OvertimeThreeWay:SuggestSystemDiffers",
  allDiffer: "App::OvertimeThreeWay:SuggestAllDiffer",
};

/** 一线工作台的加班标签：文员、申请、系统三方并排，按哪一方不同分类；照多数只在 HR 点了之后、只对一方不同的筛选结果执行。 */
export function OvertimeTab(props: { code: string; date?: string; filter?: string; state?: string; onOpenDay: (employeeId: string, date: string) => void }) {
  const L = useLocalization();
  const { code } = props;
  const departmentOptions = useDepartmentOptions();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const refresh = useRefreshReviews(code);
  const showBackendError = useBackendErrorToast();
  const resolve = usePostApiAttendancePeriodsCodeOvertimeReviewsResolve();
  const resolveFiltered = usePostApiAttendancePeriodsCodeOvertimeReviewsResolveFiltered();
  const [manualRow, setManualRow] = useState<ReviewRow | null>(null);
  const [batching, setBatching] = useState(false);

  const source = useMemo(() => createReviewSource(code), [code]);

  const t = useAbpTable(source, {
    defaultPageSize: 50,
    columns: COLUMNS,
    selectable: canDecide,
    tableOptions: TABLE_OPTIONS,
    query: {
      defaults: { State: props.state && (OVERTIME_STATES as readonly string[]).includes(props.state) ? props.state : "pending", Scope: "frontline", DepartmentId: "", IncludeSubDepartments: "", Date: props.date ?? "", Order: "employee" },
    },
    initialFilter: props.filter,
  });
  const { getSelectedRows, clearSelection, getListParams, queryForm, submitQuery } = t;
  const submitted: ListParams = getListParams();
  const grouped = submitted.Order === "employee";
  const state = String(submitted.State ?? "");
  // 标签上的数随范围、部门、日期、关键字变，不随状态筛选变：「这 n 天」要与照多数实际处理的天数一致
  const counts = useGetApiAttendancePeriodsCodeOvertimeReviews(code, { ...toParams({ ...submitted, State: "" }), ByEmployee: false, SkipCount: 0, MaxResultCount: 1 }).data;

  const groupOpen = useGroupOpen();
  const isOpen = (row: ReviewRow) => groupOpen.isOpen(row.employeeId ?? "");
  const toggle = (row: ReviewRow) => groupOpen.toggle(row.employeeId ?? "");

  const pickState = (next: string) => {
    queryForm.setFieldValue("State", next);
    void submitQuery();
  };

  /** 勾选的行一次提交；以申请、以文员各跳过没有申请、没有文员加班行的行并报数。 */
  const resolveSelected = async (basis: number) => {
    const rows = getSelectedRows() as ReviewRow[];
    const eligible = rows.filter(
      (row) =>
        (basis !== OVERTIME_BASIS.Application || row.hasRequest) && (basis !== OVERTIME_BASIS.Clerk || row.clerkMinutes != null),
    );
    const days = eligible.map(keyOf).filter((key): key is DayKey => key !== undefined);
    if (days.length === 0) {
      toast.info(L("App::OvertimeReview:BatchSkipped", rows.length));
      return;
    }
    setBatching(true);
    try {
      await resolve.mutateAsync({ code, data: { days, basis: basis as 0 | 1 | 3 } });
      toast.success(L("App::OvertimeReview:BatchDone", days.length, rows.length - days.length));
      clearSelection();
    } catch (error) {
      showBackendError(error);
    } finally {
      setBatching(false);
      await refresh();
    }
  };

  /** 导出按已提交的筛选，与列表看到的一致；不带 download，错误响应交给浏览器按内容类型展示。 */
  const exportFiltered = () => {
    const params = toParams(getListParams());
    window.location.assign(
      overtimeReviewExportUrl(code, {
        pending: params.Pending,
        agreed: params.Agreed,
        decided: params.Decided,
        threeWay: params.ThreeWay,
        frontline: params.Frontline,
        payType: params.PayType,
        departmentId: params.DepartmentId,
        includeSubDepartments: params.IncludeSubDepartments,
        date: params.Date,
        keyword: params.Filter,
        byEmployee: params.ByEmployee,
      }),
    );
  };

  const [personConfirm, setPersonConfirm] = useState<{ row: ReviewRow; basis: number } | null>(null);
  const basisLabel: Record<number, string> = {
    [PERSON_MAJORITY]: "App::OvertimeThreeWay:Majority",
    [OVERTIME_BASIS.System]: "App::Frontline:KeepSystemShort",
    [OVERTIME_BASIS.Application]: "App::OvertimeReview:ByApplicationShort",
    [OVERTIME_BASIS.Clerk]: "App::Frontline:UseClerkShort",
  };

  /** 当前筛选下全部待核对的行；只认已提交的筛选，表单里没点查询的改动不算。 */
  const resolveAllFiltered = async (basis: number, employeeId?: string, threeWay?: number) => {
    const params = toParams(getListParams());
    setBatching(true);
    try {
      const result = await resolveFiltered.mutateAsync({
        code,
        data: {
          basis: basis as 0 | 1 | 3,
          threeWay: (threeWay ?? params.ThreeWay) as 0 | 1 | 2 | 3 | 4 | 5 | undefined,
          frontline: params.Frontline ?? false,
          payType: params.PayType,
          departmentId: params.DepartmentId ?? null,
          includeSubDepartments: params.IncludeSubDepartments,
          date: params.Date ?? null,
          filter: params.Filter ?? null,
          employeeId: employeeId ?? null,
        },
      });
      toast.success(L("App::OvertimeReview:BatchDone", result.resolvedCount ?? 0, result.skippedCount ?? 0));
      clearSelection();
    } catch (error) {
      showBackendError(error);
    } finally {
      setBatching(false);
      await refresh();
    }
  };

  /** 本人一方不同的天照多数定：三类各按自己的多数依据，分三次提交；各不相同、无申请的天不动。 */
  const resolvePersonMajority = async (employeeId: string) => {
    const params = toParams(getListParams());
    setBatching(true);
    let resolved = 0;
    try {
      for (const threeWay of ODD_ONE_OUT) {
        const result = await resolveFiltered.mutateAsync({
          code,
          data: {
            basis: majorityBasis(threeWay) as 0 | 3,
            threeWay: threeWay as 1 | 2 | 3,
            frontline: params.Frontline ?? false,
            payType: params.PayType,
            departmentId: params.DepartmentId ?? null,
            includeSubDepartments: params.IncludeSubDepartments,
            date: params.Date ?? null,
            filter: params.Filter ?? null,
            employeeId,
          },
        });
        resolved += result.resolvedCount ?? 0;
      }
      toast.success(L("App::OvertimeReview:ResolvedToast", resolved));
    } catch (error) {
      showBackendError(error);
    } finally {
      setBatching(false);
      await refresh();
    }
  };

  const threeWayCount = (threeWay: number) => counts ? (counts.threeWayCounts ?? []).find((c) => c.threeWay === threeWay)?.count ?? 0 : undefined;
  const chipCounts: Record<string, number | undefined> = {
    pending: counts?.pendingCount,
    ...Object.fromEntries(OVERTIME_STATES.filter((key) => threeWayOfState(key) !== undefined).map((key) => [key, threeWayCount(threeWayOfState(key) ?? 0)])),
    agreed: counts?.agreedCount,
    decided: counts?.confirmedCount,
  };
  const currentThreeWay = threeWayOfState(state);
  const majority = majorityBasis(currentThreeWay);
  const majorityLabel = majoritySources(currentThreeWay).map((source) => L(SOURCE_KEYS[source])).join("·");
  const suggestCount = chipCounts[state] ?? 0;
  // 「各不相同」没有多数可照，只给从第一天开始逐天看；取当前筛选下排最前的一天
  const firstSplit = useGetApiAttendancePeriodsCodeOvertimeReviews(
    code,
    { ...toParams(submitted), ByEmployee: false, SkipCount: 0, MaxResultCount: 1 },
    { query: { enabled: currentThreeWay === OVERTIME_THREE_WAY.AllDiffer } },
  ).data?.items?.[0];
  const [majorityConfirm, setMajorityConfirm] = useState(false);

  const view: ReviewView = {
    code,
    openDay: props.onOpenDay,
    grouped,
    isOpen,
    toggle,
    resolvePerson: (row, basis) => setPersonConfirm({ row, basis }),
    openManual: setManualRow,
    busy: batching,
  };

  return (
    <div className="space-y-3">
      <AlertDialog open={personConfirm !== null} onOpenChange={(open) => (open ? undefined : setPersonConfirm(null))}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {L("App::OvertimeReview:PersonConfirmTitle", personConfirm?.row.employeeName ?? "", L(basisLabel[personConfirm?.basis ?? 0] ?? ""))}
            </AlertDialogTitle>
            <AlertDialogDescription>
              {personConfirm?.basis === PERSON_MAJORITY
                ? L("App::OvertimeThreeWay:PersonMajorityBody", personConfirm.row.group?.oddOneOutCount ?? 0)
                : L("App::OvertimeReview:PersonConfirmBody", personConfirm?.row.group?.pendingCount ?? 0)}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => {
                const target = personConfirm;
                setPersonConfirm(null);
                if (!target?.row.employeeId) return;
                if (target.basis === PERSON_MAJORITY) void resolvePersonMajority(target.row.employeeId);
                else void resolveAllFiltered(target.basis, target.row.employeeId);
              }}
            >
              {L(basisLabel[personConfirm?.basis ?? 0] ?? "")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <AlertDialog open={majorityConfirm} onOpenChange={setMajorityConfirm}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::OvertimeThreeWay:MajorityConfirmTitle", suggestCount, majorityLabel)}</AlertDialogTitle>
            <AlertDialogDescription>{L("App::OvertimeThreeWay:MajorityConfirmBody", L(STATE_KEYS[state] ?? ""))}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => {
                setMajorityConfirm(false);
                if (majority !== undefined) void resolveAllFiltered(majority, undefined, currentThreeWay);
              }}
            >
              {L("App::OvertimeThreeWay:TakeMajority", majorityLabel)}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <p className="max-w-3xl text-sm text-muted-foreground">{L("App::OvertimeThreeWay:Hint")}</p>
      <div className="flex flex-wrap items-center gap-1">
        {[...OVERTIME_STATES, ""].map((key) => (
          <Fragment key={key || "all"}>
            {key === "agreed" ? <span className="mx-1 h-4 w-px bg-border" aria-hidden /> : null}
            <Button size="sm" variant={state === key ? "secondary" : "ghost"} aria-pressed={state === key} onClick={() => pickState(key)}>
              {STATE_DOT[key] ? <span className={cn("size-2 rounded-full", STATE_DOT[key])} aria-hidden /> : null}
              {L(key ? STATE_KEYS[key] : "App::All")}
              {key && chipCounts[key] !== undefined ? <span className="tabular-nums text-muted-foreground">{chipCounts[key]}</span> : null}
            </Button>
          </Fragment>
        ))}
      </div>
      {SUGGEST_KEYS[state] && suggestCount > 0 ? (
        <div className="flex flex-wrap items-center gap-x-3 gap-y-2 rounded-lg bg-status-info/10 px-3.5 py-2.5 text-sm">
          <span>{L(SUGGEST_KEYS[state], suggestCount)}</span>
          <span className="flex-1" />
          {majority !== undefined && canDecide ? (
            <Button size="sm" disabled={batching} onClick={() => setMajorityConfirm(true)}>
              {L("App::OvertimeThreeWay:TakeMajority", majorityLabel)}
            </Button>
          ) : null}
          {currentThreeWay === OVERTIME_THREE_WAY.AllDiffer && firstSplit?.employeeId && firstSplit.date ? (
            <Button size="sm" variant="outline" onClick={() => props.onOpenDay(firstSplit.employeeId ?? "", firstSplit.date?.slice(0, 10) ?? "")}>
              {L("App::OvertimeThreeWay:StartFromFirst")}
              <ChevronRight width={14} height={14} />
            </Button>
          ) : null}
        </div>
      ) : null}

      <ReviewViewContext.Provider value={view}>
        <div className={cn(STICKY_HEAD, COMPARE_DENSITY, frozenColumns(canDecide))}>
          <t.Table
            empty={L("App::OvertimeReview:Empty")}
            rowProps={(row) =>
              row.group ? { className: GROUP_ROW } : grouped && !isOpen(row) ? { className: "hidden" } : { className: DAY_ROW }
            }
          >
            <t.QueryForm>
              <t.queryForm.AppField name="State">
                {(field) => (
                  <field.SelectField
                    label={L("App::OvertimeReview:State")}
                    options={[{ value: "", label: L("App::All") }, ...OVERTIME_STATES.map((key) => ({ value: key, label: L(STATE_KEYS[key]) }))]}
                  />
                )}
              </t.queryForm.AppField>
              <t.queryForm.AppField name="Scope">
                {(field) => (
                  <field.SelectField
                    label={L("App::EmployeePayType")}
                    options={[
                      { value: "frontline", label: L("App::OvertimeReview:ScopeFrontline") },
                      ...[0, 1, 2, 3].map((v) => ({ value: String(v), label: L(PAY_TYPE_KEYS[v]) })),
                      { value: "", label: L("App::All") },
                    ]}
                  />
                )}
              </t.queryForm.AppField>
              <t.queryForm.AppField name="Date">
                {(field) => <field.DateField label={L("App::OvertimeReview:Date")} />}
              </t.queryForm.AppField>
              <t.queryForm.AppField name="DepartmentId">
                {(field) => <field.ComboboxField label={L("App::SummaryDepartment")} options={departmentOptions} placeholder={L("App::All")} />}
              </t.queryForm.AppField>
              <t.queryForm.AppField name="IncludeSubDepartments">
                {(field) => (
                  <field.SelectField
                    label={L("App::SummaryDepartmentScope")}
                    options={[
                      { value: "", label: L("App::SummaryIncludeSubDepartments") },
                      { value: "0", label: L("App::SummaryOnlyThisDepartment") },
                    ]}
                  />
                )}
              </t.queryForm.AppField>
            </t.QueryForm>
            <t.Toolbar>
              {canDecide ? (
                <DropdownMenu>
                  <DropdownMenuTrigger asChild>
                    <Button size="sm" variant="outline" disabled={batching}>
                      {L("App::OvertimeReview:AllFiltered")}
                      <ChevronDown width={14} height={14} />
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent align="end">
                    <DropdownMenuItem onSelect={() => resolveAllFiltered(OVERTIME_BASIS.System)}>{L("App::OvertimeReview:AllBySystem")}</DropdownMenuItem>
                    <DropdownMenuItem onSelect={() => resolveAllFiltered(OVERTIME_BASIS.Application)}>
                      {L("App::OvertimeReview:AllByApplication")}
                    </DropdownMenuItem>
                    <DropdownMenuItem onSelect={() => resolveAllFiltered(OVERTIME_BASIS.Clerk)}>{L("App::OvertimeReview:AllByClerk")}</DropdownMenuItem>
                  </DropdownMenuContent>
                </DropdownMenu>
              ) : null}
              <Button variant="outline" size="sm" onClick={exportFiltered}>
                <Download width={14} height={14} />
                {L("App::IssueExport")}
              </Button>
            </t.Toolbar>
            {grouped ? (
              <t.Utility>
                <ExpandCollapseButton open={groupOpen.all} onSet={groupOpen.setAll} />
              </t.Utility>
            ) : null}
            <t.BulkBar>
              <Button size="sm" variant="outline" disabled={batching} onClick={() => resolveSelected(OVERTIME_BASIS.System)}>
                {L("App::OvertimeReview:UseSystem")}
              </Button>
              <Button size="sm" variant="outline" disabled={batching} onClick={() => resolveSelected(OVERTIME_BASIS.Application)}>
                {L("App::OvertimeReview:UseApplication")}
              </Button>
              <Button size="sm" variant="outline" disabled={batching} onClick={() => resolveSelected(OVERTIME_BASIS.Clerk)}>
                {L("App::OvertimeReview:UseClerk")}
              </Button>
            </t.BulkBar>
          </t.Table>
        </div>
      </ReviewViewContext.Provider>
      <div className="flex flex-wrap gap-x-4 gap-y-1.5 text-xs text-muted-foreground">
        <span className="inline-flex items-center gap-1.5">
          <span className="rounded bg-status-warning/15 px-1 font-semibold text-status-warning tabular-nums">2.0</span>
          {L("App::OvertimeThreeWay:LegendOdd")}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span className={cn("inline-block h-3 w-5 rounded-sm border border-border", "shadow-[inset_0_-2px_0_var(--color-status-success)]")} aria-hidden />
          {L("App::OvertimeThreeWay:LegendMajority")}
        </span>
        <span>{L("App::OvertimeThreeWay:LegendNoClerk")}</span>
        <span>{L("App::OvertimeThreeWay:LegendNoRequest")}</span>
        <span>{L("App::OvertimeThreeWay:LegendUnit")}</span>
      </div>

      <ManualOvertimeDialog code={code} row={manualRow} onClose={() => setManualRow(null)} />
    </div>
  );
}
