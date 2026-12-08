import { useLocalization, usePermission, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import { ChevronDown, ChevronRight, ChevronsDownUp, ChevronsUpDown, Clock, FileCheck, Monitor, RefreshCw, Undo2, Wrench, X } from "lucide-react";
import { createContext, type ReactNode, type RefObject, useCallback, useContext, useMemo, useRef, useState } from "react";
import { toast } from "sonner";
import {
  usePostApiAttendancePeriodsCodeFrontlineReconcileDecisions,
  usePostApiAttendancePeriodsCodeFrontlineReconcileDecisionsRevoke,
} from "@/api/endpoints/frontline-reconcile/frontline-reconcile";
import type {
  JcStackAttendanceSettlementFrontlineDayDto as Day,
  JcStackAttendanceSettlementFrontlineFileDto as FrontlineFile,
  JcStackAttendanceSettlementFrontlinePersonDto as Person,
  JcStackAttendanceSettlementFrontlineReconcileResultDto as Result,
  JcStackAttendanceSettlementFrontlineSheetDto as Sheet,
  JcStackAttendanceSettlementFrontlineUnmatchedDto as Unmatched,
} from "@/api/models";
import type { AbpTableSource } from "@/components/abp/crud/abp-table-source";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { ABOVE_CELL_TRIGGER, CELL_TRIGGER_META, cellTrigger } from "@/components/attendance/cell-trigger";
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
import { cn } from "@/lib/utils";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import { GapLine } from "@/routes/_layout/_authed/periods/$code/frontline/-month-figure";
import {
  DAY_ISSUE_KEYS,
  DECISION,
  type DayRow,
  type DayState,
  clerkUnavailableKey,
  decisionItems,
  pendingDayRows,
  differingTotals,
  LEAVE_TOTAL_KEY,
  WORK_HOURS_TOTAL_KEY,
  totalPair,
  COMPARE_ITEM,
  DAY_ISSUE,
  hasItem,
  withDecisions,
} from "@/routes/_layout/_authed/reconcile/-frontline";
import { dayOfWeek, punchClock, WEEKDAY_KEYS } from "@/routes/_layout/_authed/periods/$code/-overtime-review";
import {
  type DayTableRow,
  type DayGroupHead,
  causeCounts,
  clerkLeave,
  type GapTotal,
  groupDayRows,
  regularGapTotal,
  LEAVE_CAUSE_KEYS,
  LEAVE_CAUSES,
  leaveCause,
  leaveSlipMissing,
  pageUnits,
  REGULAR_CAUSE_KEYS,
  REGULAR_CAUSES,
  regularCause,
  systemLeave,
} from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import { DAY_KIND_KEYS } from "@/routes/_layout/_authed/schedules/-roster";


export const ALL = "__all__";


/** 有导入查看权限才给批次链接，没有时只显示文字。 */
export function BatchLink(props: { id: string; children: ReactNode }) {
  const can = usePermissionChecker();
  if (!can(AttendancePermissions.Imports.Default)) return <>{props.children}</>;
  return (
    <Link to="/imports/$id" params={{ id: props.id }} className="underline-offset-4 hover:underline">
      {props.children}
    </Link>
  );
}

/** 对账在用的文员表：每个文件名最近一次、没回滚的那份；改用导入之前在本页上传的没有批次。 */
export function FilesInUse(props: { files: FrontlineFile[]; refreshing: boolean; onRefresh: () => void }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  return (
    <div className="flex flex-wrap items-start justify-between gap-3 rounded-xl border bg-card px-4 py-3 text-sm">
      <div className="space-y-1">
        <p className="font-medium">{L("App::Frontline:FilesInUse")}</p>
        <ul className="space-y-0.5 text-muted-foreground">
          {props.files.map((f) => (
            <li key={`${f.fileName}-${f.importBatchId ?? "legacy"}`}>
              {f.importBatchId ? <BatchLink id={f.importBatchId}>{f.fileName}</BatchLink> : f.fileName}
              {" · "}
              {formatInstant(f.savedAtUtc, timeZone)}
              {" · "}
              {f.savedByName ?? "—"}
              {f.importBatchId ? null : ` · ${L("App::Frontline:LegacyUpload")}`}
            </li>
          ))}
        </ul>
      </div>
      <Button variant="outline" size="sm" disabled={props.refreshing} onClick={props.onRefresh}>
        <RefreshCw width={14} height={14} />
        {L("App::Reconcile:Refresh")}
      </Button>
    </div>
  );
}


const WEEKDAYS = ["日", "一", "二", "三", "四", "五", "六"];

/** 星期只由日历日期决定，按 UTC 取，不随浏览器时区偏一天。 */
export const weekdayOf = (date: string) => WEEKDAYS[new Date(`${date}T00:00:00Z`).getUTCDay()];


export function Stat(props: { label: string; value: number | undefined; warn?: boolean; hint?: string }) {
  return (
    <Card className="gap-2 py-4">
      <CardHeader className="px-4">
        <CardDescription>{props.label}</CardDescription>
      </CardHeader>
      <CardContent className="space-y-1 px-4">
        <p
          className={
            props.warn && (props.value ?? 0) > 0 ? "text-2xl tabular-nums text-status-warning" : "text-2xl tabular-nums"
          }
        >
          {props.value ?? 0}
        </p>
        {props.hint ? <p className="text-xs text-muted-foreground">{props.hint}</p> : null}
      </CardContent>
    </Card>
  );
}

/** 整份结果一次拿全，这里按页切给表格：分页脚注与真实行数一致。 */
/** 本地数据源；按人分组时一页的行数（人 + 这些人的天）多于页大小，自建 source 以免通用数据源当成没分页报警。 */
function localSource<T extends { group?: unknown }>(rows: T[], match?: (row: T, keyword: string) => boolean) {
  const all = pageUnits(rows);
  return function useLocalSource(params: ListParams): AbpTableSource<T> {
    const keyword = typeof params.Filter === "string" ? params.Filter.trim() : "";
    const units = match && keyword ? all.filter((unit) => unit.some((row) => match(row, keyword))) : all;
    const skip = Number(params.SkipCount ?? 0);
    const take = Number(params.MaxResultCount ?? units.length);
    return {
      listQuery: {
        isPending: false,
        isFetching: false,
        isError: false,
        data: { items: units.slice(skip, skip + take).flat(), totalCount: units.length },
      },
      pageCount: Math.max(Math.ceil(units.length / take), 1),
      totalCount: units.length,
      can: { create: false, update: false, delete: false },
      supportsFilter: match !== undefined,
    };
  };
}

export function useLocalTable<T extends { id?: string; group?: unknown }>(
  rows: T[],
  columns: TableColumnDef<T>[],
  selectable = false,
  menu?: (row: T) => ReactNode,
  /** 给了就在工具栏左侧出内建搜索框，按它在本地筛；要模块级或 useCallback 的稳定引用。 */
  match?: (row: T, keyword: string) => boolean,
) {
  const source = useMemo(() => localSource(rows, match), [rows, match]);
  return useAbpTable(source, {
    defaultPageSize: 100,
    columns,
    selectable,
    row: menu ? { edit: false, delete: false, menu } : undefined,
    tableOptions: GROUP_ROWS_UNSELECTABLE,
  });
}

/** 按人分组插进来的人头行不可勾选：批量只作用于逐日行。 */
const GROUP_ROWS_UNSELECTABLE = {
  enableRowSelection: (row: { original: { group?: unknown } }) => !row.original.group,
};

export const hours = (n: number | null | undefined) => String(Math.round((n ?? 0) * 10) / 10);

/** 后端 AttendanceIssueFlags 的位。 */
export const ISSUE_FLAG = {
  Late: 1,
  EarlyLeave: 2,
  MissingCheckIn: 4,
  MissingCheckOut: 8,
  Absent: 16,
  ShiftMismatch: 32,
} as const;

export function TheirCell({ row }: { row: DayRow }) {
  const L = useLocalization();
  const overtime = row.day.theirOvertimeHours ?? 0;
  return (
    <span className="tabular-nums">
      {row.day.theirText || L("App::WeComReconcile:Blank")}
      {overtime > 0 ? (
        <span className="ml-1 text-muted-foreground">{L("App::Frontline:Overtime", hours(overtime))}</span>
      ) : null}
    </span>
  );
}

export function OurCell({ row }: { row: DayRow }) {
  const L = useLocalization();
  const d = row.day;
  const parts: string[] = [];
  if (d.ourDayKind == null) parts.push(L("App::Frontline:NoSchedule"));
  else if (d.ourDayKind !== 0) parts.push(L(DAY_KIND_KEYS[d.ourDayKind] ?? String(d.ourDayKind)));
  if ((d.ourHours ?? 0) > 0 || d.ourDayKind === 0) parts.push(L("App::Frontline:Hours", hours(d.ourHours)));
  for (const leave of d.ourLeaves ?? [])
    parts.push(
      `${L(LEAVE_TYPE_KEYS[leave.leaveType ?? -1] ?? String(leave.leaveType))} ${L("App::Frontline:Hours", hours((leave.minutes ?? 0) / 60))}`,
    );
  if (d.ourOvertimeCounted && (d.ourOvertimeHours ?? 0) > 0)
    parts.push(L("App::Frontline:Overtime", hours(d.ourOvertimeHours)));
  if ((d.ourAbsentMinutes ?? 0) > 0) parts.push(L("App::Frontline:Absent", d.ourAbsentMinutes ?? 0));
  const flags = d.ourIssueFlags ?? 0;
  if ((d.ourLateMinutes ?? 0) > 0) parts.push(L("App::Frontline:Late", d.ourLateMinutes ?? 0));
  if ((d.ourEarlyLeaveMinutes ?? 0) > 0) parts.push(L("App::Frontline:EarlyLeave", d.ourEarlyLeaveMinutes ?? 0));
  if (flags & ISSUE_FLAG.MissingCheckIn) parts.push(L("App::Frontline:MissingCheckIn"));
  if (flags & ISSUE_FLAG.MissingCheckOut) parts.push(L("App::Frontline:MissingCheckOut"));
  // 缺卡时把打了几张卡带上：0 张是没来，有卡却缺卡多半是卡不在班次的打卡时段里
  if (flags & (ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut))
    parts.push(L("App::Frontline:Punches", d.ourPunchCount ?? 0));
  return (
    <span className="tabular-nums">
      {parts.join("，")}
      {d.ourPending ? (
        <StatusBadge status="warning" className="ml-1">
          {L("App::Frontline:MismatchPending")}
        </StatusBadge>
      ) : null}
    </span>
  );
}

export function IssueCell({ row }: { row: DayRow }) {
  const L = useLocalization();
  const issues = row.day.issues ?? 0;
  return (
    <span className="space-x-1">
      <span>
        {DAY_ISSUE_KEYS.filter(([bit]) => (issues & bit) !== 0)
          .map(([, key]) => L(key))
          .join("、") || "—"}
      </span>
      {leaveSlipMissing(row.day) ? <StatusBadge status="warning">{L("App::FrontlineWorkbench:NoLeaveSlip")}</StatusBadge> : null}
    </span>
  );
}

export const STATE_KEYS: Record<DayState, [string, "warning" | "info" | "success" | "neutral"]> = {
  pending: ["App::Frontline:StatePending", "warning"],
  useClerk: ["App::Frontline:StateUseClerk", "info"],
  keepSystem: ["App::Frontline:StateKeepSystem", "success"],
  settled: ["App::Frontline:StateSettled", "neutral"],
};

export function StateCell({ row }: { row: DayRow }) {
  const L = useLocalization();
  const [key, tone] = STATE_KEYS[row.state];
  return (
    <span className="space-x-1">
      <StatusBadge status={tone}>{L(key)}</StatusBadge>
      {row.day.decisionStale ? <StatusBadge status="warning">{L("App::Frontline:Stale")}</StatusBadge> : null}
    </span>
  );
}

/**
 * 按人分组的展开状态：默认全部收起；全部展开、全部收起重设默认并清掉逐人点过的记录。
 * 人多时先看人头行的待处理天数，再点开要处理的人。
 */
export function useGroupOpen() {
  const [all, setAll] = useState(false);
  const [overrides, setOverrides] = useState<Map<string, boolean>>(() => new Map());
  const isOpen = (employeeId: string) => overrides.get(employeeId) ?? all;
  return {
    all,
    isOpen,
    toggle: (employeeId: string) => setOverrides((prev) => new Map(prev).set(employeeId, !isOpen(employeeId))),
    setAll: (open: boolean) => {
      setAll(open);
      setOverrides(new Map());
    },
  };
}

/** 表格功能图标组里的一个钮（经 `t.Utility` 放在筛选钮之后）：当前收起时全部展开，展开时全部收起。 */
export function ExpandCollapseButton(props: { open: boolean; onSet: (open: boolean) => void }) {
  const L = useLocalization();
  const label = L(props.open ? "App::Frontline:CollapseAll" : "App::Frontline:ExpandAll");
  return (
    <Button size="icon" variant="ghost" className="size-8 text-muted-foreground" title={label} aria-label={label} onClick={() => props.onSet(!props.open)}>
      {props.open ? <ChevronsDownUp width={16} height={16} /> : <ChevronsUpDown width={16} height={16} />}
    </Button>
  );
}

/** 分组的展开状态与人头上的一次处理经 context 交给单元格，列定义留在模块级。 */
type DayGroupView = {
  grouped: boolean;
  /** 这个人在当前筛选下的天，人头行的合计用。 */
  rowsOf: (employeeId: string) => DayRow[];
  /** 人头行姓名下写的计薪方式（对账结果里没有，取工作台的人）。 */
  payTypeOf?: (employeeId: string) => string | undefined;
  isOpen: (employeeId: string) => boolean;
  toggle: (employeeId: string) => void;
  batch: (employeeId: string, decision: BatchDecision) => void;
};
const DayGroupContext = createContext<DayGroupView>({ grouped: false, rowsOf: () => [], isOpen: () => true, toggle: () => {}, batch: () => {} });

function GroupNameCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const view = useContext(DayGroupContext);
  const open = view.isOpen(row.employeeId);
  const meta = [row.weComAccount, (row.department ?? "").split("/").at(-1), view.payTypeOf?.(row.employeeId)].filter(Boolean).join(" · ");
  return (
    <div className="flex items-start gap-1 whitespace-nowrap">
      <button
        type="button"
        className={cn("mt-0.5 rounded p-0.5 text-muted-foreground hover:bg-background", ABOVE_CELL_TRIGGER)}
        aria-label={L(open ? "App::OvertimeReview:Collapse" : "App::OvertimeReview:Expand")}
        aria-expanded={open}
        onClick={() => view.toggle(row.employeeId)}
      >
        {open ? <ChevronDown width={14} height={14} /> : <ChevronRight width={14} height={14} />}
      </button>
      <div>
        <p className="flex items-center gap-0.5">
          <EmployeeLink employeeId={row.employeeId} name={row.name} fill>
            <span className="font-medium">{row.name}</span>
          </EmployeeLink>
          <ChevronRight width={14} height={14} className="text-muted-foreground" aria-hidden />
        </p>
        {meta ? <p className="text-[11px] font-normal text-muted-foreground">{meta}</p> : null}
      </div>
    </div>
  );
}

function GroupDecideCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const a = useContext(DayActionsContext)?.current;
  const view = useContext(DayGroupContext);
  if (!a?.canDecide || (row.group?.pending ?? 0) === 0) return null;
  const all = L("App::FrontlineDrawer:All");
  return (
    <DecisionSegment
      disabled={a.busy}
      options={[
        { value: "system", label: L("App::Frontline:KeepSystemShort"), sub: all, className: BATCH_OPTION },
        { value: "clerk", label: L("App::Frontline:UseClerkShort"), sub: all, className: BATCH_OPTION },
      ]}
      onSelect={(next) => view.batch(row.employeeId, next === "clerk" ? DECISION.UseClerk : DECISION.KeepSystem)}
    />
  );
}

const BATCH_OPTION = "min-w-13";

const dayCol = createAbpColumns<DayTableRow>();

/** 行内操作走 ref：选择、解除依赖当前结果，放进列定义的依赖会让列模型随每次选择重建。 */
type RowActions = {
  submit: (rows: DayRow[], decision: typeof DECISION.UseClerk | typeof DECISION.KeepSystem) => Promise<void>;
  undo: (rows: DayRow[]) => Promise<void>;
  canDecide: boolean;
  canRevoke: boolean;
  busy: boolean;
};

/** 分段按钮：几个依据并排，当前选中的高亮；点已选中的不动。 */
export function DecisionSegment(props: {
  /** `sub` 写在主文字下面一行（如来源名），有它时按钮变成两行。 */
  options: { value: string; label: ReactNode; sub?: ReactNode; disabled?: boolean; title?: string; className?: string }[];
  value?: string;
  disabled?: boolean;
  onSelect: (value: string) => void;
}) {
  return (
    <ToggleGroup
      type="single"
      variant="outline"
      size="sm"
      value={props.value ?? ""}
      onValueChange={(next) => (next && next !== props.value ? props.onSelect(next) : undefined)}
    >
      {props.options.map((o) => (
        <ToggleGroupItem
          key={o.value}
          value={o.value}
          disabled={props.disabled || o.disabled}
          title={o.title}
          className={cn(
            "px-2 text-xs whitespace-nowrap data-[state=on]:bg-primary data-[state=on]:text-primary-foreground",
            o.sub != null ? "h-auto min-w-12 flex-col gap-0 py-0.5 leading-tight" : "h-7",
            o.className,
          )}
        >
          {o.sub != null ? (
            <>
              <span className="text-[13px] font-semibold tabular-nums">{o.label}</span>
              <span className="text-[10.5px] opacity-75">{o.sub}</span>
            </>
          ) : (
            o.label
          )}
        </ToggleGroupItem>
      ))}
    </ToggleGroup>
  );
}

/** 行内处理读 ref 里的最新函数：放进列定义的依赖会让列模型随每次选择重建。 */
const DayActionsContext = createContext<RefObject<RowActions> | null>(null);

function DecideCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const a = useContext(DayActionsContext)?.current;
  if (!a?.canDecide) return null;
  const value = row.day.decision === DECISION.UseClerk ? "clerk" : row.day.decision === DECISION.KeepSystem ? "system" : undefined;
  return (
    <DecisionSegment
      value={value}
      disabled={a.busy}
      options={[
        { value: "clerk", label: L("App::Frontline:UseClerkShort"), disabled: !row.day.canUseClerk },
        { value: "system", label: L("App::Frontline:KeepSystemShort") },
      ]}
      onSelect={(next) => void a.submit([row], next === "clerk" ? DECISION.UseClerk : DECISION.KeepSystem)}
    />
  );
}

/** 人员：姓名点进个人详情，下面一行企微账号。 */
export function PersonNameCell(props: { employeeId: string; name?: string | null; account?: string | null }) {
  return (
    <div className="whitespace-nowrap">
      <EmployeeLink employeeId={props.employeeId} name={props.name} fill>
        <span className="font-medium">{props.name}</span>
      </EmployeeLink>
      {props.account ? <p className="text-xs text-muted-foreground">{props.account}</p> : null}
    </div>
  );
}

/** 日期：月-日加星期，点开当天核对抽屉。 */
export function DayDateCell(props: { employeeId: string; date?: string | null }) {
  const L = useLocalization();
  const date = props.date ?? "";
  return (
    <span className="whitespace-nowrap">
      <EmployeeLink employeeId={props.employeeId} date={date}>
        <span className="tabular-nums underline decoration-muted-foreground decoration-dashed underline-offset-4 hover:text-primary">{date.slice(5, 10)}</span>
      </EmployeeLink>
      {date ? <span className="ml-1 text-xs text-muted-foreground">{L(WEEKDAY_KEYS[dayOfWeek(date)])}</span> : null}
    </span>
  );
}

function GroupDaysCell({ head }: { head: DayGroupHead }) {
  const L = useLocalization();
  return <span className="whitespace-nowrap text-muted-foreground tabular-nums">{L("App::FrontlineWorkbench:Days", head.count)}</span>;
}

function GroupStateCell({ head }: { head: DayGroupHead }) {
  const L = useLocalization();
  return head.pending > 0 ? (
    <StatusBadge status="warning">{L("App::FrontlineWorkbench:DaysPending", head.pending)}</StatusBadge>
  ) : (
    <StatusBadge status="success">{L("App::OvertimeReview:GroupSettled")}</StatusBadge>
  );
}

/** 分组时姓名、部门只写在人头行，逐日行留空，与加班标签一样。 */
function DayNameCell({ row }: { row: DayTableRow }) {
  const view = useContext(DayGroupContext);
  if (row.group) return <GroupNameCell row={row} />;
  if (view.grouped) return null;
  return <PersonNameCell employeeId={row.employeeId} name={row.name} account={row.weComAccount} />;
}

function DayDepartmentCell({ row }: { row: DayTableRow }) {
  const view = useContext(DayGroupContext);
  if (view.grouped && !row.group) return null;
  return <DepartmentLeaf path={row.department} />;
}

/** 正班、请假标签各自的列与原因筛选；不给时是通用的逐日差异列（关了加班核对时的加班标签）。 */
export type DayTableKind = "regular" | "leave";

type CauseConfig = { causes: readonly string[]; causeOf: (day: Day) => string; keys: Record<string, string> };
const CAUSES: Record<DayTableKind, CauseConfig> = {
  regular: { causes: REGULAR_CAUSES, causeOf: regularCause, keys: REGULAR_CAUSE_KEYS },
  leave: { causes: LEAVE_CAUSES, causeOf: leaveCause, keys: LEAVE_CAUSE_KEYS },
};

const tenth = (n: number | null | undefined) => (Math.round((n ?? 0) * 10) / 10).toFixed(1);
const sameTenth = (a: number | null | undefined, b: number | null | undefined) => Math.round((a ?? 0) * 10) === Math.round((b ?? 0) * 10);

/** 并排比的数：和另一方不一样的那一方标警示底色。 */
function Figure(props: { odd?: boolean; muted?: boolean; children: ReactNode }) {
  return (
    <span
      className={cn(
        "font-medium tabular-nums",
        props.muted && "font-normal text-muted-foreground",
        props.odd && "rounded bg-status-warning/15 px-1 font-semibold text-status-warning",
      )}
    >
      {props.children}
    </span>
  );
}

function DiffLine(props: { tone: "warning" | "error"; main: ReactNode; sub?: ReactNode; stale?: boolean }) {
  const L = useLocalization();
  return (
    <div className="whitespace-nowrap text-xs">
      <p className={cn("font-semibold", props.tone === "warning" ? "text-status-warning" : "text-status-error")}>{props.main}</p>
      {props.sub ? <p className="text-[11px] text-muted-foreground">{props.sub}</p> : null}
      {props.stale ? <StatusBadge status="warning" className="mt-0.5">{L("App::Frontline:Stale")}</StatusBadge> : null}
    </div>
  );
}

/** 人头行的差异格：还有几天待处理，或已处理完。 */
function GroupPendingBadge({ head, gap }: { head: DayGroupHead; gap?: GapTotal }) {
  const L = useLocalization();
  return head.pending > 0 ? (
    <div>
      <StatusBadge status="warning">{L("App::FrontlineDrawer:DaysPending", head.pending)}</StatusBadge>
      {gap ? <GapLine source="system" gap={gap} /> : null}
    </div>
  ) : (
    <StatusBadge status="success">{L("App::OvertimeReview:GroupSettled")}</StatusBadge>
  );
}

/** 班次 · 打卡：系统这天排的班，下面写首末卡；只有一张卡时按缺哪张写「无」，一张都没有标红。 */
function ShiftPunchCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  if (row.group) return null;
  const d = row.day;
  const shift =
    d.ourDayKind == null ? L("App::Frontline:NoSchedule") : d.ourDayKind !== 0 ? L(DAY_KIND_KEYS[d.ourDayKind] ?? String(d.ourDayKind)) : (d.ourShiftName ?? "—");
  const clock = (local: string | null | undefined) => {
    const p = punchClock(local, d.date);
    if (!p) return L("App::FrontlineRegular:NoPunchSide");
    return `${p.nextDay ? `${L("App::NextDay")} ` : p.monthDay ? `${p.monthDay} ` : ""}${p.clock}`;
  };
  const flags = d.ourIssueFlags ?? 0;
  const one = d.ourFirstPunchLocal != null && d.ourFirstPunchLocal === d.ourLastPunchLocal;
  const punches =
    d.ourFirstPunchLocal == null ? (
      <span className="text-status-error">{L("App::OvertimeThreeWay:NoPunchDay")}</span>
    ) : one ? (
      flags & ISSUE_FLAG.MissingCheckIn ? `${L("App::FrontlineRegular:NoPunchSide")} – ${clock(d.ourLastPunchLocal)}` : `${clock(d.ourFirstPunchLocal)} – ${L("App::FrontlineRegular:NoPunchSide")}`
    ) : (
      `${clock(d.ourFirstPunchLocal)} – ${clock(d.ourLastPunchLocal)}`
    );
  return (
    <div className="max-w-44 whitespace-nowrap">
      <p className="truncate" title={shift}>
        {shift}
      </p>
      <p className="text-[11px] text-muted-foreground tabular-nums">{punches}</p>
    </div>
  );
}

function RegularSystemCell({ row }: { row: DayTableRow }) {
  const view = useContext(DayGroupContext);
  if (row.group) return <Figure>{tenth(view.rowsOf(row.employeeId).reduce((sum, r) => sum + (r.day.ourHours ?? 0), 0))}</Figure>;
  const d = row.day;
  return <Figure odd={d.theirHours != null && !sameTenth(d.ourHours, d.theirHours)}>{tenth(d.ourHours)}</Figure>;
}

/** 文员的正班小时；只写了符号没写小时的照抄原文。 */
function RegularClerkCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const view = useContext(DayGroupContext);
  if (row.group) return <Figure>{tenth(view.rowsOf(row.employeeId).reduce((sum, r) => sum + (r.day.theirHours ?? 0), 0))}</Figure>;
  const d = row.day;
  if (d.theirHours == null) return <Figure muted>{d.theirText || L("App::WeComReconcile:Blank")}</Figure>;
  return <Figure>{tenth(d.theirHours)}</Figure>;
}

/** 差多少：系统比文员多或少几小时，下面写差异类；工时一样的（旷工、节假日对不上）只写差异类。 */
function RegularDiffCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const view = useContext(DayGroupContext);
  if (row.group) return <GroupPendingBadge head={row.group} gap={regularGapTotal(view.rowsOf(row.employeeId))} />;
  const d = row.day;
  if (row.state === "settled") return <StatusBadge status="neutral">{L("App::Frontline:StateSettled")}</StatusBadge>;
  const issues = DAY_ISSUE_KEYS.filter(([bit]) => ((d.issues ?? 0) & bit) !== 0).map(([, key]) => L(key)).join("、");
  const gap = (d.ourHours ?? 0) - (d.theirHours ?? 0);
  const main =
    d.theirHours != null && !sameTenth(d.ourHours, d.theirHours)
      ? L(gap > 0 ? "App::FrontlineDay:SystemMore" : "App::FrontlineDay:SystemLess", tenth(Math.abs(gap)))
      : issues;
  return <DiffLine tone="warning" main={main} sub={main === issues ? undefined : issues} stale={d.decisionStale} />;
}

type WhyTag = { text: string; tone: "warning" | "error" | "muted" };

/** 系统这天为什么是这个数：排班、缺卡、迟到早退、旷工，缺卡和没卡时带上打了几张。 */
function regularWhy(d: Day, L: (key: string, ...args: (string | number)[]) => string): WhyTag[] {
  const tags: WhyTag[] = [];
  if (d.ourDayKind == null) tags.push({ text: L("App::Frontline:NoSchedule"), tone: "warning" });
  else if (d.ourDayKind !== 0) tags.push({ text: L(DAY_KIND_KEYS[d.ourDayKind] ?? String(d.ourDayKind)), tone: "muted" });
  const flags = d.ourIssueFlags ?? 0;
  if (flags & ISSUE_FLAG.MissingCheckIn) tags.push({ text: L("App::Frontline:MissingCheckIn"), tone: "warning" });
  if (flags & ISSUE_FLAG.MissingCheckOut) tags.push({ text: L("App::Frontline:MissingCheckOut"), tone: "warning" });
  if ((d.ourLateMinutes ?? 0) > 0) tags.push({ text: L("App::Frontline:Late", d.ourLateMinutes ?? 0), tone: "warning" });
  if ((d.ourEarlyLeaveMinutes ?? 0) > 0) tags.push({ text: L("App::Frontline:EarlyLeave", d.ourEarlyLeaveMinutes ?? 0), tone: "warning" });
  if ((d.ourAbsentMinutes ?? 0) > 0) tags.push({ text: L("App::FrontlineRegular:AbsentHours", tenth((d.ourAbsentMinutes ?? 0) / 60)), tone: "error" });
  if (flags & (ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut) || ((d.ourAbsentMinutes ?? 0) > 0 && (d.ourPunchCount ?? 0) === 0))
    tags.push({ text: L("App::Frontline:Punches", d.ourPunchCount ?? 0), tone: "muted" });
  if (d.ourPending) tags.push({ text: L("App::Frontline:MismatchPending"), tone: "warning" });
  return tags;
}

const WHY_TONE: Record<WhyTag["tone"], string> = {
  warning: "bg-status-warning/15 text-status-warning",
  error: "bg-status-error/15 text-status-error",
  muted: "bg-muted text-muted-foreground",
};

function RegularWhyCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  if (row.group) return null;
  const tags = regularWhy(row.day, L);
  if (tags.length === 0) return <span className="text-muted-foreground">—</span>;
  return (
    <div className="flex flex-wrap gap-1">
      {tags.map((t) => (
        <span key={t.text} className={cn("rounded px-1.5 text-xs whitespace-nowrap", WHY_TONE[t.tone])}>
          {t.text}
        </span>
      ))}
    </div>
  );
}

function useLeaveText() {
  const L = useLocalization();
  return {
    system: (d: Day) => {
      const leave = systemLeave(d);
      return leave ? `${leave.types.map((t) => L(LEAVE_TYPE_KEYS[t] ?? String(t))).join("、")} ${tenth(leave.hours)}` : undefined;
    },
    clerk: (d: Day) => {
      const leave = clerkLeave(d);
      return leave ? `${leave.keys.map((k) => L(k)).join("、")} ${tenth(leave.hours)}` : undefined;
    },
    /** 按钮上只写假别与小时，不带文员表符号。 */
    clerkPlain: (d: Day) => {
      const leave = clerkLeave(d);
      return leave ? `${leave.keys.map((k) => L(`${k}Plain`)).join("、")} ${tenth(leave.hours)}` : undefined;
    },
  };
}

function LeaveSystemCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const text = useLeaveText();
  const view = useContext(DayGroupContext);
  if (row.group)
    return <span className="whitespace-nowrap text-xs text-muted-foreground">{L("App::FrontlineLeave:GroupSystem", view.rowsOf(row.employeeId).filter((r) => systemLeave(r.day)).length)}</span>;
  const shown = text.system(row.day);
  const cause = leaveCause(row.day);
  return <Figure odd={row.state === "pending" && (cause === "noslip" || cause === "duration")}>{shown ?? L("App::FrontlineDay:NoLeaveSlip")}</Figure>;
}

function LeaveClerkCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  const text = useLeaveText();
  const view = useContext(DayGroupContext);
  if (row.group)
    return <span className="whitespace-nowrap text-xs text-muted-foreground">{L("App::FrontlineLeave:GroupClerk", view.rowsOf(row.employeeId).filter((r) => clerkLeave(r.day)).length)}</span>;
  const shown = text.clerk(row.day);
  const cause = leaveCause(row.day);
  return (
    <Figure odd={row.state === "pending" && (cause === "clerkmiss" || cause === "type")} muted={!shown && cause !== "clerkmiss"}>
      {shown ?? L("App::FrontlineDay:ClerkMissed")}
    </Figure>
  );
}

/** 差在哪一侧：无假单、文员没记、假别不同（错色）、时长差多少。 */
function LeaveDiffCell({ row }: { row: DayTableRow }) {
  const L = useLocalization();
  if (row.group) return <GroupPendingBadge head={row.group} />;
  if (row.state === "settled") return <StatusBadge status="neutral">{L("App::Frontline:StateSettled")}</StatusBadge>;
  const d = row.day;
  const stale = d.decisionStale;
  switch (leaveCause(d)) {
    case "noslip":
      return <DiffLine tone="warning" main={L("App::FrontlineLeave:DiffNoSlip")} stale={stale} />;
    case "clerkmiss":
      return <DiffLine tone="warning" main={L("App::FrontlineLeave:DiffClerkMiss")} stale={stale} />;
    case "type": {
      const clerk = clerkLeave(d)?.keys.map((k) => L(k)).join("、") ?? "—";
      const system = (systemLeave(d)?.types ?? []).map((t) => L(LEAVE_TYPE_KEYS[t] ?? String(t))).join("、");
      return <DiffLine tone="error" main={L("App::FrontlineDay:LeaveType")} sub={L("App::FrontlineLeave:TypePair", clerk, system)} stale={stale} />;
    }
    default: {
      const gap = (systemLeave(d)?.hours ?? 0) - (clerkLeave(d)?.hours ?? 0);
      return <DiffLine tone="warning" main={L(gap > 0 ? "App::FrontlineDay:SystemMore" : "App::FrontlineDay:SystemLess", tenth(Math.abs(gap)))} stale={stale} />;
    }
  }
}

/** 定为：系统在前，按钮上写这一方的数；不能以文员为准的灰掉、悬停说原因；定过的旁边给撤销。 */
function KindDecideCell({ row, kind }: { row: DayTableRow; kind: DayTableKind }) {
  const L = useLocalization();
  const text = useLeaveText();
  const a = useContext(DayActionsContext)?.current;
  if (row.group) return <GroupDecideCell row={row} />;
  if (!a?.canDecide) return null;
  const d = row.day;
  const value = d.decision === DECISION.UseClerk ? "clerk" : d.decision === DECISION.KeepSystem ? "system" : undefined;
  const noLeave = L("App::FrontlineDay:NoLeave");
  const [system, clerk] =
    kind === "regular"
      ? [tenth(d.ourHours), d.theirHours != null ? tenth(d.theirHours) : d.theirText || "—"]
      : [text.system(d) ?? noLeave, text.clerkPlain(d) ?? noLeave];
  const unavailable = clerkUnavailableKey(d);
  return (
    <div className="flex items-center gap-1.5">
      <DecisionSegment
        value={value}
        disabled={a.busy}
        options={[
          { value: "system", label: system, sub: L("App::OvertimeThreeWay:SourceSystem"), className: BATCH_OPTION },
          {
            value: "clerk",
            label: clerk,
            sub: L("App::OvertimeThreeWay:SourceClerk"),
            disabled: !d.canUseClerk,
            title: unavailable ? L(unavailable) : undefined,
            // 原语给禁用按钮 pointer-events-none，悬停提示就出不来；这里要靠悬停说为什么不能以文员为准
            className: cn(BATCH_OPTION, "disabled:pointer-events-auto disabled:cursor-not-allowed"),
          },
        ]}
        onSelect={(next) => void a.submit([row], next === "clerk" ? DECISION.UseClerk : DECISION.KeepSystem)}
      />
      {value && a.canRevoke ? (
        <Button type="button" variant="link" size="sm" className="h-auto px-0 text-xs" disabled={a.busy} onClick={() => void a.undo([row])}>
          {L("App::OvertimeReview:Revoke")}
        </Button>
      ) : null}
    </div>
  );
}

const PAIR = { align: "right" as const, className: "min-w-20" };
const PAIR_FIRST = { ...PAIR, className: "min-w-20 border-l border-border" };
const PAIR_LAST = { ...PAIR, className: "min-w-20 border-r border-border" };

function kindColumns(kind: DayTableKind): TableColumnDef<DayTableRow>[] {
  const head = [
    dayCol.display({ id: "name", header: columnHeader("App::FrontlineWorkbench:Person"), meta: CELL_TRIGGER_META, cell: ({ row }) => <DayNameCell row={row.original} /> }),
    dayCol.display({
      id: "date",
      header: columnHeader("App::Frontline:Date"),
      meta: { className: "min-w-22" },
      cell: ({ row }) =>
        row.original.group ? <GroupDaysCell head={row.original.group} /> : <DayDateCell employeeId={row.original.employeeId} date={row.original.day.date} />,
    }),
  ];
  const decide = dayCol.display({ id: "decide", header: columnHeader("App::OvertimeThreeWay:Decide"), cell: ({ row }) => <KindDecideCell row={row.original} kind={kind} /> });
  if (kind === "regular")
    return [
      ...head,
      dayCol.display({ id: "shift", header: columnHeader("App::FrontlineRegular:ShiftPunch"), cell: ({ row }) => <ShiftPunchCell row={row.original} /> }),
      dayCol.display({ id: "system", header: columnHeader("App::OvertimeThreeWay:SourceSystem"), meta: PAIR_FIRST, cell: ({ row }) => <RegularSystemCell row={row.original} /> }),
      dayCol.display({ id: "clerk", header: columnHeader("App::OvertimeThreeWay:SourceClerk"), meta: PAIR_LAST, cell: ({ row }) => <RegularClerkCell row={row.original} /> }),
      dayCol.display({ id: "diff", header: columnHeader("App::OvertimeThreeWay:Diff"), meta: { className: "min-w-28" }, cell: ({ row }) => <RegularDiffCell row={row.original} /> }),
      dayCol.display({ id: "why", header: columnHeader("App::FrontlineRegular:Why"), cell: ({ row }) => <RegularWhyCell row={row.original} /> }),
      decide,
    ];
  return [
    ...head,
    dayCol.display({ id: "system", header: columnHeader("App::FrontlineLeave:SystemSlip"), meta: PAIR_FIRST, cell: ({ row }) => <LeaveSystemCell row={row.original} /> }),
    dayCol.display({ id: "clerk", header: columnHeader("App::FrontlineLeave:ClerkMark"), meta: PAIR_LAST, cell: ({ row }) => <LeaveClerkCell row={row.original} /> }),
    dayCol.display({ id: "diff", header: columnHeader("App::OvertimeThreeWay:Diff"), meta: { className: "min-w-28" }, cell: ({ row }) => <LeaveDiffCell row={row.original} /> }),
    decide,
  ];
}

function dayColumns(): TableColumnDef<DayTableRow>[] {
  return [
    dayCol.display({
      id: "name",
      header: columnHeader("App::FrontlineWorkbench:Person"),
      meta: CELL_TRIGGER_META,
      cell: ({ row }) => <DayNameCell row={row.original} />,
    }),
    dayCol.display({
      id: "date",
      header: columnHeader("App::Frontline:Date"),
      cell: ({ row }) =>
        row.original.group ? (
          <GroupDaysCell head={row.original.group} />
        ) : (
          <DayDateCell employeeId={row.original.employeeId} date={row.original.day.date} />
        ),
    }),
    dayCol.display({
      id: "department",
      header: columnHeader("App::WeComReconcile:Department"),
      cell: ({ row }) => <DayDepartmentCell row={row.original} />,
    }),
    dayCol.display({
      id: "theirs",
      header: columnHeader("App::Frontline:Clerk"),
      cell: ({ row }) => (row.original.group ? null : <TheirCell row={row.original} />),
    }),
    dayCol.display({
      id: "ours",
      header: columnHeader("App::WeComReconcile:Ours"),
      cell: ({ row }) => (row.original.group ? null : <OurCell row={row.original} />),
    }),
    dayCol.display({
      id: "issues",
      header: columnHeader("App::Frontline:Issues"),
      cell: ({ row }) => (row.original.group ? null : <IssueCell row={row.original} />),
    }),
    dayCol.display({
      id: "state",
      header: columnHeader("App::FrontlineWorkbench:Status"),
      cell: ({ row }) => (row.original.group ? <GroupStateCell head={row.original.group} /> : <StateCell row={row.original} />),
    }),
    dayCol.display({
      id: "decide",
      header: columnHeader("App::Frontline:Decide"),
      cell: ({ row }) => (row.original.group ? <GroupDecideCell row={row.original} /> : <DecideCell row={row.original} />),
    }),
  ];
}

/** 部门只显示最末一级，悬停看完整路径；按部门搜索仍匹配完整路径。 */
export function DepartmentLeaf(props: { path?: string | null }) {
  return <span title={props.path ?? ""}>{(props.path ?? "").split("/").at(-1)}</span>;
}

/** 行末「…」菜单：以文员为何不可用、解除（选过的天）、纠正系统；以文员、以系统在行内分段按钮里。读 ref 里的最新处理函数，菜单不随每次选择重建。 */
function RowMenuItems(props: { code: string; row: DayRow; actions: RefObject<RowActions> }) {
  const L = useLocalization();
  const { row } = props;
  const a = props.actions.current;
  const decided = (row.day.decision ?? DECISION.None) !== DECISION.None;
  const opener = useContext(SheetOpenerContext);
  return (
    <>
      {a?.canDecide && clerkUnavailableKey(row.day) ? (
        <p className="max-w-56 px-2 py-1.5 text-xs text-muted-foreground">{L(clerkUnavailableKey(row.day) ?? "")}</p>
      ) : null}
      {a?.canRevoke && decided ? (
        <DropdownMenuItem disabled={a.busy} onSelect={() => void a.undo([row])}>
          <Undo2 width={14} height={14} />
          {L("App::Frontline:RevokeOne")}
        </DropdownMenuItem>
      ) : null}
      <DropdownMenuItem onSelect={() => opener?.openDay(row.employeeId, row.day.date ?? "")}>
        <Wrench width={14} height={14} />
        {L("App::Frontline:CorrectSystem")}
      </DropdownMenuItem>
      {opener?.openOvertimeReview && hasIssue(row, DAY_ISSUE.Overtime) ? (
        <DropdownMenuItem onSelect={() => opener.openOvertimeReview?.(row)}>
          <Clock width={14} height={14} />
          {L("App::Frontline:GoOvertimeReview")}
        </DropdownMenuItem>
      ) : null}
    </>
  );
}

export const hasIssue = (row: DayRow, bit: number) => ((row.day.issues ?? 0) & bit) === bit;

/** 点姓名开这个人的整月抽屉，点日期（含「纠正系统」）开当日详情抽屉；对账页不跳走。 */
export type SheetOpener = {
  openPerson: (employeeId: string, name: string) => void;
  openDay: (employeeId: string, date: string) => void;
  /** 加班差异到加班核对里定，带上这一天与这个人。 */
  openOvertimeReview?: (row: DayRow) => void;
};
export const SheetOpenerContext = createContext<SheetOpener | null>(null);

export function EmployeeLink(props: {
  employeeId: string;
  name?: string | null;
  date?: string | null;
  className?: string;
  /** 只放图标时给读屏与悬停提示用的文字。 */
  label?: string;
  /** 铺满所在单元格，列要配 `CELL_TRIGGER_META`。 */
  fill?: boolean;
  children: ReactNode;
}) {
  const opener = useContext(SheetOpenerContext);
  return (
    <button
      type="button"
      aria-label={props.label}
      title={props.label}
      data-cell-trigger={props.fill ? "" : undefined}
      className={cn("text-left underline-offset-4 hover:underline", props.fill && cellTrigger.className, props.className)}
      onClick={() =>
        props.date
          ? opener?.openDay(props.employeeId, props.date)
          : opener?.openPerson(props.employeeId, props.name ?? "")
      }
    >
      {props.children}
    </button>
  );
}

/** 并排对数的表（加班三方、综合月合计）：行比通用表格松一些，格内上下留白、行高随两行内容走，表头矮一档。
 *  主题里表格单元格的上下内距与中文表头字号是不分层的规则，工具类压不过，只能加 `!`。 */
export const COMPARE_DENSITY =
  "[&_thead_th]:h-8 [&_thead_th]:px-2.5 [&_thead_th]:text-xs! [&_thead_th]:normal-case [&_thead_th]:tracking-normal [&_tbody_td]:h-auto [&_tbody_td]:px-2.5 [&_tbody_td]:py-[7px]! [&_tbody_td]:leading-normal [&_thead_tr:nth-child(2)_th]:px-2.5!";

/** 逐日差异表冻结表头：data-table 的容器改成纵向滚动容器，表头粘在它顶部，底色不透明以免行从下面透出来。 */
export const STICKY_HEAD =
  "[&_[data-slot=table-container]]:max-h-[70vh] [&_[data-slot=table-container]]:overflow-auto [&_thead_th]:sticky [&_thead_th]:top-0 [&_thead_th]:z-[15] [&_thead_th]:bg-muted";
/** 两行表头（分组表头 + 来源列）也冻结：第二行贴在第一行下面，行高同 COMPARE_DENSITY。表头层级高于格里抬起的按钮（ABOVE_CELL_TRIGGER 的 z-10）。 */
export const STICKY_TWO_ROW_HEAD = `${STICKY_HEAD} [&_thead_tr:nth-child(2)_th]:top-8`;

/** 有建议的原因（缺卡、旷工、不上班；无假单、文员没记）才出提示条：一句该怎么处理，加「这 n 天以系统 / 以文员」，先确认再执行。 */
const CAUSE_HINT_KEYS: Record<string, string> = {
  "regular:missing": "App::FrontlineRegular:HintMissing",
  "regular:absent": "App::FrontlineRegular:HintAbsent",
  "regular:offday": "App::FrontlineRegular:HintOffDay",
  "leave:noslip": "App::FrontlineLeave:HintNoSlip",
  "leave:clerkmiss": "App::FrontlineLeave:HintClerkMiss",
};

const KIND_HINT_KEYS: Record<DayTableKind, string> = {
  regular: "App::FrontlineRegular:TabHint",
  leave: "App::FrontlineLeave:TabHint",
};

/** 表下的图例：标色的是哪一方、标签是什么、单位。 */
function KindLegend({ kind }: { kind: DayTableKind }) {
  const L = useLocalization();
  const odd = "rounded bg-status-warning/15 px-1 font-semibold text-status-warning tabular-nums";
  return (
    <div className="mt-3 flex flex-wrap gap-x-4 gap-y-1.5 text-xs text-muted-foreground">
      {kind === "regular" ? (
        <>
          <span className="inline-flex items-center gap-1.5">
            <span className={odd}>4.0</span>
            {L("App::FrontlineRegular:LegendOdd")}
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className={cn("rounded px-1.5", WHY_TONE.warning)}>{L("App::Frontline:MissingCheckOut")}</span>
            {L("App::FrontlineRegular:LegendWhy")}
          </span>
          <span>{L("App::FrontlineRegular:LegendUnit")}</span>
        </>
      ) : (
        <>
          <span className="inline-flex items-center gap-1.5">
            <span className={odd}>{L("App::FrontlineDay:NoLeaveSlip")}</span>
            {L("App::FrontlineLeave:LegendOdd")}
          </span>
          <span>{L("App::FrontlineLeave:LegendMarks")}</span>
          <span>{L("App::FrontlineLeave:LegendUnit")}</span>
        </>
      )}
    </div>
  );
}

function CauseHint(props: {
  kind: DayTableKind;
  cause: string;
  count: number;
  busy: boolean;
  canDecide: boolean;
  action?: ReactNode;
  onBatch: (decision: BatchDecision) => void;
}) {
  const L = useLocalization();
  const key = CAUSE_HINT_KEYS[`${props.kind}:${props.cause}`];
  if (!key) return null;
  return (
    <div className="mb-3 flex flex-wrap items-center gap-x-3 gap-y-2 rounded-lg bg-status-info/10 px-3.5 py-2.5 text-sm">
      <span className="min-w-0 flex-1">{L(key, props.count)}</span>
      {props.action}
      {props.canDecide ? (
        <>
          <Button type="button" size="sm" variant="outline" disabled={props.busy} onClick={() => props.onBatch(DECISION.KeepSystem)}>
            {L("App::FrontlineRegular:BatchSystem", props.count)}
          </Button>
          <Button type="button" size="sm" variant="outline" disabled={props.busy} onClick={() => props.onBatch(DECISION.UseClerk)}>
            {L("App::FrontlineRegular:BatchClerk", props.count)}
          </Button>
        </>
      ) : null}
    </div>
  );
}

/** 逐日差异表；正班、请假标签给 `kind`，按系统一侧的原因筛、出各自的列；不给时按差异类筛（`issueKeys` 收窄选项）。 */
export function DayTable(props: {
  code: string;
  result: Result;
  rows: DayRow[];
  onChange: (r: Result) => void;
  kind?: DayTableKind;
  issueKeys?: [number, string][];
  toolbar?: ReactNode;
  /** 从综合标签跳来时预选的差异类（没给 `kind` 时）。 */
  issue?: number;
  /** 从综合标签跳来时预选的原因（给了 `kind` 时）。 */
  cause?: string;
  /** 按原因筛出来时提示条里多给的动作（如无假单的导出催补假单名单）。 */
  causeAction?: (cause: string) => ReactNode;
  payTypeOf?: (employeeId: string) => string | undefined;
  /** 从综合标签跳来时只看这个人；工具栏给一个可去掉的标签。 */
  person?: { employeeId: string; name: string };
  onClearPerson?: () => void;
}) {
  const L = useLocalization();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const canRevoke = usePermission(AttendancePermissions.Corrections.Revoke);
  const config = props.kind ? CAUSES[props.kind] : undefined;
  const [issue, setIssue] = useState(
    config ? (props.cause && config.causes.includes(props.cause) ? props.cause : ALL) : props.issue !== undefined ? String(props.issue) : ALL,
  );
  const personId = props.person?.employeeId;
  const [state, setState] = useState<string>("pending");

  const personRows = useMemo(() => (personId ? props.rows.filter((r) => r.employeeId === personId) : props.rows), [props.rows, personId]);
  const filtered = useMemo(
    () =>
      personRows.filter(
        (r) =>
          (issue === ALL || (config ? config.causeOf(r.day) === issue : ((r.day.issues ?? 0) & Number(issue)) !== 0)) &&
          (state === ALL || r.state === state),
      ),
    [personRows, config, issue, state],
  );
  // 原因下拉的计数只看待处理的天，不随状态筛选变：「这 n 天」要等于批量实际处理的天数
  const causeCount = useMemo(() => (config ? causeCounts(personRows, config.causeOf) : new Map<string, number>()), [personRows, config]);
  const causePending = useMemo(
    () => (config && issue !== ALL ? personRows.filter((r) => r.state === "pending" && config.causeOf(r.day) === issue) : []),
    [personRows, config, issue],
  );
  const grouped = true;
  const tableRows = useMemo<DayTableRow[]>(() => groupDayRows(filtered), [filtered]);
  const groupOpen = useGroupOpen();
  const { isOpen } = groupOpen;

  const actions = useRef<RowActions>({
    submit: async () => {},
    undo: async () => {},
    canDecide,
    canRevoke,
    busy: false,
  });
  const columns = useMemo(() => (props.kind ? kindColumns(props.kind) : dayColumns()), [props.kind]);
  const rowMenu = useCallback(
    (row: DayTableRow) => (row.group ? null : <RowMenuItems code={props.code} row={row} actions={actions} />),
    [props.code],
  );
  const t = useLocalTable(tableRows, columns, canDecide || canRevoke, rowMenu);
  const { getSelectedRows, clearSelection } = t;
  const { code, result, onChange } = props;

  const { submit, undo, busy } = useDecisionActions(code, result, onChange, clearSelection);
  actions.current = { submit, undo, canDecide, canRevoke, busy };
  const selectedDays = () => (getSelectedRows() as DayTableRow[]).filter((r) => !r.group);
  const choose = (decision: typeof DECISION.UseClerk | typeof DECISION.KeepSystem) => submit(selectedDays(), decision);
  const unchoose = () => undo(selectedDays());

  const personBatch = usePersonBatch(submit, busy);
  const groupView: DayGroupView = {
    grouped,
    rowsOf: (employeeId) => filtered.filter((r) => r.employeeId === employeeId),
    payTypeOf: props.payTypeOf,
    isOpen,
    toggle: groupOpen.toggle,
    // 只交本人在这张表里（当前筛选下）待处理的天，别的标签的差异不跟着一起定
    batch: (employeeId, decision) =>
      personBatch.open(
        (result.people ?? []).filter((p) => p.employeeId === employeeId),
        decision,
        filtered.filter((r) => r.employeeId === employeeId && r.state === "pending"),
      ),
  };

  return (
    <DayActionsContext.Provider value={actions}>
    <DayGroupContext.Provider value={groupView}>
    {props.kind ? <p className="mb-3 max-w-3xl text-sm text-muted-foreground">{L(KIND_HINT_KEYS[props.kind])}</p> : null}
    {props.kind && issue !== ALL && causePending.length > 0 ? (
      <CauseHint
        kind={props.kind}
        cause={issue}
        count={causePending.length}
        busy={busy}
        canDecide={canDecide}
        action={props.causeAction?.(issue)}
        onBatch={(decision) =>
          personBatch.open(
            (result.people ?? []).filter((p) => causePending.some((r) => r.employeeId === p.employeeId)),
            decision,
            causePending,
          )
        }
      />
    ) : null}
    <div className={cn(STICKY_HEAD, props.kind && COMPARE_DENSITY)}>
      <t.Table
        empty={L("App::Frontline:Empty")}
        rowProps={(row) =>
          row.group ? { className: "bg-muted/70 font-medium hover:bg-muted" } : grouped && !isOpen(row.employeeId) ? { className: "hidden" } : {}
        }
      >
        <t.Filters>
          <Select value={issue} onValueChange={setIssue}>
            <SelectTrigger className="w-52" aria-label={L("App::Frontline:Issues")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL}>{L("App::Frontline:AllIssues")}</SelectItem>
              {config
                ? config.causes.map((cause) => (
                    <SelectItem key={cause} value={cause}>
                      {L(config.keys[cause])}
                      <span className="ml-1 text-muted-foreground tabular-nums">{causeCount.get(cause) ?? 0}</span>
                    </SelectItem>
                  ))
                : (props.issueKeys ?? DAY_ISSUE_KEYS).map(([bit, key]) => (
                    <SelectItem key={bit} value={String(bit)}>
                      {L(key)}
                    </SelectItem>
                  ))}
            </SelectContent>
          </Select>
          <Select value={state} onValueChange={setState}>
            <SelectTrigger className="w-36" aria-label={L("App::Frontline:State")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL}>{L("App::All")}</SelectItem>
              {(Object.keys(STATE_KEYS) as DayState[]).map((s) => (
                <SelectItem key={s} value={s}>
                  {L(STATE_KEYS[s][0])}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {props.person ? (
            <Button type="button" size="sm" variant="secondary" onClick={props.onClearPerson} aria-label={L("App::FrontlineSummary:ClearPerson")}>
              {L("App::FrontlineSummary:OnlyPerson", props.person.name)}
              <X width={14} height={14} />
            </Button>
          ) : null}
        </t.Filters>
        {props.toolbar ? <t.Toolbar>{props.toolbar}</t.Toolbar> : null}
        <t.Utility>
          <ExpandCollapseButton open={groupOpen.all} onSet={groupOpen.setAll} />
        </t.Utility>
        <t.BulkBar>
          {canDecide ? (
            <>
              <Button size="sm" variant="outline" disabled={busy} onClick={() => choose(DECISION.UseClerk)}>
                {L("App::Frontline:UseClerk")}
              </Button>
              <Button size="sm" variant="outline" disabled={busy} onClick={() => choose(DECISION.KeepSystem)}>
                {L("App::Frontline:KeepSystem")}
              </Button>
            </>
          ) : null}
          {canRevoke ? (
            <Button size="sm" variant="outline" disabled={busy} onClick={unchoose}>
              {L("App::Frontline:Revoke")}
            </Button>
          ) : null}
        </t.BulkBar>
      </t.Table>
    </div>
    {props.kind ? <KindLegend kind={props.kind} /> : null}
    {personBatch.dialog}
    </DayGroupContext.Provider>
    </DayActionsContext.Provider>
  );
}

type PersonRow = Person & { id?: string };
const personCol = createAbpColumns<PersonRow>();

function TotalsCell({ person }: { person: Person }) {
  const L = useLocalization();
  const items = differingTotals(person.totals);
  if (items.length === 0) return <span className="text-muted-foreground">—</span>;
  return (
    <span className="tabular-nums">
      {items.map(({ total: t, ignored }, i) => (
        <span key={t.key ?? i} className={ignored ? "text-muted-foreground" : undefined}>
          {i > 0 ? "；" : ""}
          {L("App::Frontline:TotalDiff", t.key ?? "", t.theirText || "0", hours(t.ours), t.unit ?? "")}
          {ignored ? L("App::Frontline:TotalIgnored") : ""}
        </span>
      ))}
    </span>
  );
}

function personColumns(): TableColumnDef<PersonRow>[] {
  return [
    personCol.display({
      id: "name",
      header: columnHeader("App::WeComReconcile:Name"),
      meta: CELL_TRIGGER_META,
      cell: ({ row }) => (
        <EmployeeLink employeeId={row.original.employeeId ?? ""} name={row.original.name} fill>
          {row.original.name}
        </EmployeeLink>
      ),
    }),
    personCol.display({
      id: "department",
      header: columnHeader("App::WeComReconcile:Department"),
      cell: ({ row }) => <DepartmentLeaf path={row.original.department} />,
    }),
    personCol.display({
      id: "group",
      header: columnHeader("App::Frontline:AttendanceGroup"),
      cell: ({ row }) => row.original.attendanceGroup,
    }),
    personCol.display({
      id: "pending",
      header: columnHeader("App::Frontline:PendingDays"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{row.original.pendingDays ?? 0}</span>,
    }),
    personCol.display({
      id: "totals",
      header: columnHeader("App::Frontline:Totals"),
      cell: ({ row }) => <TotalsCell person={row.original} />,
    }),
  ];
}

export function PeopleTable(props: { code: string; result: Result; people: Person[]; onChange: (r: Result) => void }) {
  const L = useLocalization();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const rows = useMemo(
    () => props.people.map((p): PersonRow => ({ ...p, id: `${p.employeeId}|${p.source}` })),
    [props.people],
  );
  const columns = useMemo(() => personColumns(), []);
  const openBatch = useRef<OpenBatch>(() => {});
  const rowMenu = useCallback((row: PersonRow) => <PersonBatchItems person={row} open={openBatch} />, []);
  const t = useLocalTable(rows, columns, canDecide, canDecide ? rowMenu : undefined);
  const { getSelectedRows, clearSelection } = t;
  const { submit, busy } = useDecisionActions(props.code, props.result, props.onChange, clearSelection);
  const batch = usePersonBatch(submit, busy);
  openBatch.current = batch.open;
  return (
    <>
      <t.Table empty={L("App::Frontline:Empty")}>
        <t.BulkBar>
          {canDecide ? (
            <>
              <Button
                size="sm"
                variant="outline"
                disabled={busy}
                onClick={() => batch.open(getSelectedRows() as Person[], DECISION.UseClerk)}
              >
                {L("App::Frontline:UseClerk")}
              </Button>
              <Button
                size="sm"
                variant="outline"
                disabled={busy}
                onClick={() => batch.open(getSelectedRows() as Person[], DECISION.KeepSystem)}
              >
                {L("App::Frontline:KeepSystem")}
              </Button>
            </>
          ) : null}
        </t.BulkBar>
      </t.Table>
      {batch.dialog}
    </>
  );
}

export type BatchDecision = typeof DECISION.UseClerk | typeof DECISION.KeepSystem;
/** `rows` 给了就只交这些天（某个标签里本人的待处理天），不给就交这些人所有待处理天。 */
type OpenBatch = (people: Person[], decision: BatchDecision, rows?: DayRow[]) => void;

/** 一个人的一键确认菜单项；读 ref 里的最新打开函数，菜单不随每次选择重建。 */
function PersonBatchItems(props: { person: Person; open: RefObject<OpenBatch> }) {
  const L = useLocalization();
  const none = (props.person.pendingDays ?? 0) === 0;
  return (
    <>
      <DropdownMenuItem disabled={none} onSelect={() => props.open.current([props.person], DECISION.UseClerk)}>
        <FileCheck width={14} height={14} />
        {L("App::Frontline:UseClerk")}
      </DropdownMenuItem>
      <DropdownMenuItem disabled={none} onSelect={() => props.open.current([props.person], DECISION.KeepSystem)}>
        <Monitor width={14} height={14} />
        {L("App::Frontline:KeepSystem")}
      </DropdownMenuItem>
    </>
  );
}

/** 按人一键确认：只交这些人的待处理天，先在确认框里列出每人待处理天数与总工时，确认后与逐天选择走同一个提交。 */
export function usePersonBatch(submit: (rows: DayRow[], decision: BatchDecision) => Promise<void>, busy: boolean) {
  const L = useLocalization();
  // 关闭时只收起、不清空：淡出动画期间确认框还在显示这次的人与天数
  const [target, setTarget] = useState<{ people: Person[]; decision: BatchDecision; rows?: DayRow[] } | null>(null);
  const [shown, setShown] = useState(false);
  const open = useCallback<OpenBatch>(
    (people, decision, rows) => {
      if ((rows ?? pendingDayRows(people)).length === 0) {
        toast.info(L("App::Frontline:BatchNothingPending"));
        return;
      }
      setTarget({ people, decision, rows });
      setShown(true);
    },
    [L],
  );
  const rows = useMemo(() => (target ? (target.rows ?? pendingDayRows(target.people)) : []), [target]);
  const daysOf = (person: Person) => rows.filter((r) => r.employeeId === person.employeeId && r.source === person.source).length;
  const clerk = target?.decision === DECISION.UseClerk ? decisionItems(rows, DECISION.UseClerk) : undefined;
  const people = (target?.people ?? []).filter((p) => daysOf(p) > 0);
  const confirm = async () => {
    if (!target) return;
    await submit(rows, target.decision);
    setShown(false);
  };

  const dialog = (
    <AlertDialog
      open={shown}
      onOpenChange={(isOpen) => {
        if (!isOpen && !busy) setShown(false);
      }}
    >
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>
            {L(
              target?.decision === DECISION.UseClerk ? "App::Frontline:BatchUseClerkTitle" : "App::Frontline:BatchKeepSystemTitle",
              people.length,
              rows.length,
            )}
          </AlertDialogTitle>
          <AlertDialogDescription>
            {clerk
              ? L("App::Frontline:BatchUseClerkHint", clerk.items.length, clerk.unavailable)
              : L("App::Frontline:BatchKeepSystemHint")}
          </AlertDialogDescription>
        </AlertDialogHeader>
        <ul className="max-h-60 space-y-1 overflow-auto text-sm">
          {people.map((p) => (
            <li key={`${p.employeeId}|${p.source}`} className="flex justify-between gap-4 tabular-nums">
              <span>{p.name}</span>
              <span className="text-muted-foreground">
                {L(
                  "App::Frontline:BatchPersonLine",
                  daysOf(p),
                  totalPair(p.totals, WORK_HOURS_TOTAL_KEY)?.text ?? "—",
                  totalPair(p.totals, LEAVE_TOTAL_KEY)?.text ?? "—",
                )}
              </span>
            </li>
          ))}
        </ul>
        <AlertDialogFooter>
          <AlertDialogCancel disabled={busy}>{L("Form:Cancel")}</AlertDialogCancel>
          <AlertDialogAction
            disabled={busy || (clerk?.items.length ?? rows.length) === 0}
            onClick={(event) => {
              // AlertDialogAction 是 Radix Close：不阻止默认行为，请求发出前就关掉了
              event.preventDefault();
              void confirm();
            }}
          >
            {L(target?.decision === DECISION.UseClerk ? "App::Frontline:UseClerk" : "App::Frontline:KeepSystem")}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
  return { open, dialog };
}

type SheetRow = Sheet & { id?: string };
const sheetCol = createAbpColumns<SheetRow>();
const sheetColumns: TableColumnDef<SheetRow>[] = [
  sheetCol.display({
    id: "file",
    header: columnHeader("App::Frontline:File"),
    cell: ({ row }) => row.original.fileName,
  }),
  sheetCol.display({
    id: "sheet",
    header: columnHeader("App::Frontline:Sheet"),
    cell: ({ row }) => row.original.sheetName,
  }),
  sheetCol.display({
    id: "month",
    header: columnHeader("App::Frontline:Month"),
    cell: ({ row }) => row.original.month ?? "—",
  }),
  sheetCol.display({
    id: "people",
    header: columnHeader("App::Frontline:People"),
    meta: { align: "right" },
    cell: ({ row }) => <span className="tabular-nums">{row.original.people ?? 0}</span>,
  }),
  sheetCol.display({
    id: "used",
    header: columnHeader("App::Frontline:Used"),
    cell: ({ row }) => <SheetUsed sheet={row.original} />,
  }),
];

function SheetUsed({ sheet }: { sheet: Sheet }) {
  const L = useLocalization();
  return sheet.used ? (
    <StatusBadge status="success">{L("App::Frontline:SheetUsed")}</StatusBadge>
  ) : (
    <span className="text-muted-foreground">{L("App::Frontline:SheetSkipped", sheet.skipReason ?? "")}</span>
  );
}

export function SheetTable(props: { sheets: Sheet[] }) {
  const L = useLocalization();
  const rows = useMemo(
    () => props.sheets.map((s, i): SheetRow => ({ ...s, id: `${s.fileName}|${s.sheetName}|${i}` })),
    [props.sheets],
  );
  const t = useLocalTable(rows, sheetColumns);
  return <t.Table empty={L("App::Frontline:Empty")} />;
}

type UnmatchedRow = Unmatched & { id?: string };
const unmatchedCol = createAbpColumns<UnmatchedRow>();
const unmatchedColumns: TableColumnDef<UnmatchedRow>[] = [
  unmatchedCol.display({
    id: "name",
    header: columnHeader("App::WeComReconcile:Name"),
    cell: ({ row }) => row.original.name,
  }),
  unmatchedCol.display({
    id: "source",
    header: columnHeader("App::Frontline:SourceColumn"),
    cell: ({ row }) => row.original.source,
  }),
  unmatchedCol.display({
    id: "reason",
    header: columnHeader("App::Frontline:Reason"),
    cell: ({ row }) => <UnmatchedReason reason={row.original.reason} />,
  }),
];

function UnmatchedReason({ reason }: { reason?: string | null }) {
  const L = useLocalization();
  return <span>{L(reason === "Duplicate" ? "App::Frontline:Duplicate" : "App::Frontline:NotFound")}</span>;
}

export function UnmatchedTable(props: { rows: Unmatched[] }) {
  const L = useLocalization();
  const rows = useMemo(
    () => props.rows.map((u, i): UnmatchedRow => ({ ...u, id: `${u.source}|${u.name}|${i}` })),
    [props.rows],
  );
  const t = useLocalTable(rows, unmatchedColumns);
  return <t.Table empty={L("App::Frontline:NoUnmatched")} />;
}

/** 后端 FrontlineDecisionBatchInput.Items 的上限。 */
const MAX_DECISIONS_PER_REQUEST = 500;

/** 选择与解除：逐日差异表的勾选、行内按钮、逐人逐天格子与按人一键确认共用；成功后就地改结果缓存。 */
export function useDecisionActions(code: string, result: Result, onChange: (r: Result) => void, onDone?: () => void) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const decide = usePostApiAttendancePeriodsCodeFrontlineReconcileDecisions().mutateAsync;
  const revoke = usePostApiAttendancePeriodsCodeFrontlineReconcileDecisionsRevoke().mutateAsync;
  const [busy, setBusy] = useState(false);

  const submit = useCallback(
    async (rows: DayRow[], decision: typeof DECISION.UseClerk | typeof DECISION.KeepSystem) => {
      const { items, skipped, unavailable } = decisionItems(rows, decision);
      if (items.length === 0) {
        toast.info(L("App::Frontline:NothingToChoose", skipped));
        return;
      }
      const addsWorkday = decision === DECISION.UseClerk && rows.some((r) => r.day.clerkAddsWorkday);
      setBusy(true);
      const done: { employeeId: string; date: string }[] = [];
      try {
        // 后端一次最多收 500 天；按人一键确认多选几个人就会超过，分批提交，中途失败时已提交的保留
        for (let i = 0; i < items.length; i += MAX_DECISIONS_PER_REQUEST) {
          const chunk = items.slice(i, i + MAX_DECISIONS_PER_REQUEST);
          await decide({ code, data: {
              items: chunk,
              compareItems: result.compareItems,
            },
          });
          done.push(...chunk.map((c) => ({ employeeId: c.employeeId ?? "", date: c.date ?? "" })));
        }
        toast.success(
          L(
            decision === DECISION.UseClerk ? "App::Frontline:ChoseClerk" : "App::Frontline:ChoseSystem",
            items.length,
            skipped,
          ) +
            (unavailable > 0 ? ` ${L("App::Frontline:SkippedUnavailable", unavailable)}` : "") +
            (addsWorkday ? ` ${L("App::Frontline:AddsWorkdayDone")}` : "") +
            (decision === DECISION.UseClerk ? ` ${L("App::Frontline:ChoseClerkOvertimeByReview")}` : "") +
            (decision === DECISION.UseClerk && !hasItem(result.compareItems, COMPARE_ITEM.LeaveType)
              ? ` ${L("App::Frontline:ChoseClerkLeaveTypeKept")}`
              : ""),
        );
        onDone?.();
      } catch (error) {
        showError(error);
      } finally {
        if (done.length > 0) onChange(withDecisions(result, done, decision));
        setBusy(false);
      }
    },
    [decide, code, result, onChange, onDone, L, showError],
  );

  /** 逐天解除；中途失败就停，已解除的保留。 */
  const undo = useCallback(
    async (selected: DayRow[]) => {
      const rows = selected.filter((r) => (r.day.decision ?? 0) !== DECISION.None);
      if (rows.length === 0) {
        toast.info(L("App::Frontline:NothingToRevoke"));
        return;
      }
      setBusy(true);
      const done: { employeeId: string; date: string }[] = [];
      try {
        for (const row of rows) {
          await revoke({ code, data: { employeeId: row.employeeId, date: row.day.date } });
          done.push({ employeeId: row.employeeId, date: row.day.date ?? "" });
        }
        toast.success(L("App::Frontline:Revoked", done.length));
        onDone?.();
      } catch (error) {
        showError(error);
      } finally {
        onChange(withDecisions(result, done, DECISION.None));
        setBusy(false);
      }
    },
    [revoke, code, result, onChange, onDone, L, showError],
  );
  return { submit, undo, busy };
}

export const CELL_TONE: Record<DayState, string> = {
  pending: "bg-status-warning/15",
  useClerk: "bg-status-info/15",
  keepSystem: "bg-status-success/15",
  settled: "",
};

/** 系统一侧的简写：有假记「假」、旷工「旷」、节假日「节」、休息日「休」，其余写工时。 */
export function ourShort(row: DayRow, L: (key: string) => string): string {
  const d = row.day;
  if ((d.ourLeaves ?? []).length > 0)
    return `${L("App::Frontline:ShortLeave")}${hours((d.ourLeaves ?? []).reduce((sum, l) => sum + (l.minutes ?? 0), 0) / 60)}`;
  if ((d.ourAbsentMinutes ?? 0) > 0 && (d.ourHours ?? 0) === 0) return L("App::Frontline:ShortAbsent");
  if ((d.ourIssueFlags ?? 0) & (ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut) && (d.ourHours ?? 0) === 0)
    return L("App::Frontline:ShortMissing");
  if (d.ourDayKind === 2 || d.ourDayKind === 3 || d.ourDayKind === 4) return L("App::Frontline:ShortHoliday");
  if (d.ourDayKind == null || d.ourDayKind === 1)
    return (d.ourHours ?? 0) > 0 ? hours(d.ourHours) : L("App::Frontline:ShortRest");
  return hours(d.ourHours);
}

