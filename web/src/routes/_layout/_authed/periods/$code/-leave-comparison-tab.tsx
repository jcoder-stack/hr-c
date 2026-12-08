import { PermissionGuard, useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { type keepPreviousData, useQueryClient } from "@tanstack/react-query";
import { useParams } from "@tanstack/react-router";
import { useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendancePeriodsCodeLeaveComparisonsQueryKey,
  useGetApiAttendancePeriodsCodeLeaveComparisons,
  usePostApiAttendancePeriodsCodeLeaveComparisonsLeaveRequestIdDecide,
  usePostApiAttendancePeriodsCodeLeaveComparisonsLeaveRequestIdRevoke,
} from "@/api/endpoints/leave-comparison/leave-comparison";
import type {
  GetApiAttendancePeriodsCodeLeaveComparisonsParams,
  JcStackAttendanceSettlementLeaveComparisonDto as LeaveComparisonDto,
} from "@/api/models";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { useDepartmentOptions } from "@/components/attendance/lookups";
import { adjustmentText } from "@/components/attendance/request-adjustment";
import { formatRequestSpan } from "@/components/attendance/request-span";
import { formatInstant, toDateInput } from "@/components/attendance/time";
import { useHoursFormat } from "@/components/attendance/time-format";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Button } from "@/components/ui/button";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import {
  basisParts,
  COMPARISON_STATE_KEYS,
  COMPARISON_STATE_TONE,
  COMPARISON_STATUS,
  COMPARISON_TAB,
  comparisonState,
  DURATION_SIDE,
  signedMinutes,
} from "@/routes/_layout/_authed/periods/$code/-leave-comparison";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

/** 一行一张请假；`createCrudService` 的行类型要可选 `id`，这里永不赋值。 */
type ComparisonRow = LeaveComparisonDto & { id?: string };

const ROUTE = "/_layout/_authed/periods/$code/leave-review" as const;
const HOURLY = 0;

/** 状态与部门范围用字符串：留空为默认，`pruneEmpty` 只剔 `""`，布尔默认值会让筛选计数在默认态显示 1。 */
function toParams(params: ListParams): GetApiAttendancePeriodsCodeLeaveComparisonsParams {
  return {
    Tab: COMPARISON_TAB.SingleDay,
    Filter: params.Filter ? String(params.Filter) : undefined,
    DepartmentId: params.DepartmentId ? String(params.DepartmentId) : undefined,
    IncludeSubDepartments: params.IncludeSubDepartments !== "0",
    Status: params.Status === "" || params.Status === undefined ? undefined : (Number(params.Status) as 0 | 1),
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

function createComparisonListHook(code: string) {
  return function useComparisonList(
    params: ListParams,
    options?: { query?: { placeholderData?: typeof keepPreviousData } },
  ) {
    const query = useGetApiAttendancePeriodsCodeLeaveComparisons(code, toParams(params), {
      query: { placeholderData: options?.query?.placeholderData },
    });
    return {
      ...query,
      data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
    };
  };
}

/** 选择或撤回后重算在后台跑，计入时长要等它算完；先把对比列表与工作台卡片的缓存作废，状态立刻更新。 */
function useRefreshComparisons(code: string) {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeLeaveComparisonsQueryKey(code) });
}

/** 姓名带请假首日打开逐日弹层，直接展开那天的当日详情。 */
function EmployeeCell(props: { row: ComparisonRow }) {
  const { code } = useParams({ from: ROUTE });
  const { employeeId, employeeName, startLocal } = props.row;
  if (!employeeId) return <span>{employeeName}</span>;
  return (
    <EmployeePeriodLink code={code} employeeId={employeeId} date={toDateInput(startLocal)} name={employeeName} fill>
      {employeeName}
    </EmployeePeriodLink>
  );
}

function SpanCell(props: { row: ComparisonRow }) {
  const L = useLocalization();
  const { row } = props;
  const leaveType = row.leaveType === undefined ? undefined : LEAVE_TYPE_KEYS[row.leaveType];
  const span = formatRequestSpan({ granularity: HOURLY, startLocal: row.startLocal, endLocal: row.endLocal }, String);
  return (
    <div className="space-y-0.5">
      <p className="whitespace-nowrap tabular-nums">{span}</p>
      <p className="text-xs text-muted-foreground">
        {leaveType ? L(leaveType) : null}
        {row.reason ? ` · ${row.reason}` : null}
      </p>
    </div>
  );
}

function MinutesCell(props: { minutes: number | undefined; signed?: boolean }) {
  const formatDuration = useHoursFormat();
  const text = props.signed
    ? signedMinutes(props.minutes, (m) => formatDuration(m))
    : formatDuration(props.minutes);
  // 差值是 HR 要盯的数：两边不一致就标红，一眼看出差多少
  const differs = props.signed && !!props.minutes;
  return <span className={cn("whitespace-nowrap tabular-nums", differs && "font-medium text-destructive")}>{text}</span>;
}

/** 系统核算的依据：班次、单据落在班内的时段、班外不计与扣掉的分钟、申请口径原因。 */
function BasisCell(props: { row: ComparisonRow }) {
  const L = useLocalization();
  const formatDuration = useHoursFormat();
  const { row } = props;
  const leaveType = row.leaveType === undefined ? undefined : LEAVE_TYPE_KEYS[row.leaveType];
  const adjustment = adjustmentText(row.basis?.adjustment, row.systemMinutes, leaveType ? L(leaveType) : "", L, row.basis?.inShiftMinutes);
  const parts = basisParts(row, L, (m) => formatDuration(m), adjustment);
  if (parts.length === 0) return <span className="text-muted-foreground">—</span>;
  return <p className="text-xs leading-relaxed text-muted-foreground">{parts.join(L("App::AdjustReasonSeparator"))}</p>;
}

function StateCell(props: { row: ComparisonRow }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const state = comparisonState(props.row);
  const decision = props.row.decision;
  return (
    <div className="space-y-0.5">
      <StatusBadge status={COMPARISON_STATE_TONE[state]}>{L(COMPARISON_STATE_KEYS[state])}</StatusBadge>
      {state === "stale" ? (
        <p className="text-xs text-muted-foreground">{L("App::LeaveComparison:StaleHint", props.row.staleStatedText)}</p>
      ) : null}
      {decision && (state === "stated" || state === "system") ? (
        <p className="whitespace-nowrap text-xs text-muted-foreground tabular-nums">
          {decision.decidedByName ?? ""} {formatInstant(decision.decidedAt, timeZone)}
        </p>
      ) : null}
    </div>
  );
}

/** 两边都能选；已确认的可以撤回或改选。 */
function ActionsCell(props: { row: ComparisonRow }) {
  const L = useLocalization();
  const { code } = useParams({ from: ROUTE });
  const refresh = useRefreshComparisons(code);
  const showBackendError = useBackendErrorToast();
  const decide = usePostApiAttendancePeriodsCodeLeaveComparisonsLeaveRequestIdDecide();
  const revoke = usePostApiAttendancePeriodsCodeLeaveComparisonsLeaveRequestIdRevoke();
  const { row } = props;
  const state = comparisonState(row);
  const leaveRequestId = row.leaveRequestId;
  if (!leaveRequestId) return null;
  const busy = decide.isPending || revoke.isPending;

  const choose = async (side: number) => {
    try {
      await decide.mutateAsync({ code, leaveRequestId, data: { side: side as 0 | 1 } });
      toast.success(L(side === DURATION_SIDE.Stated ? "App::LeaveComparison:ChoseStatedToast" : "App::LeaveComparison:ChoseSystemToast"));
      await refresh();
    } catch (error) {
      showBackendError(error);
    }
  };
  const undo = async () => {
    try {
      await revoke.mutateAsync({ code, leaveRequestId });
      toast.success(L("App::LeaveComparison:RevokedToast"));
      await refresh();
    } catch (error) {
      showBackendError(error);
    }
  };

  return (
    <div className="flex flex-wrap justify-end gap-1.5">
      <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
        {state !== "stated" ? (
          <Button size="sm" variant="outline" disabled={busy} onClick={() => choose(DURATION_SIDE.Stated)}>
            {L("App::LeaveComparison:UseStated")}
          </Button>
        ) : null}
        {state !== "system" ? (
          <Button size="sm" variant="outline" disabled={busy} onClick={() => choose(DURATION_SIDE.System)}>
            {L("App::LeaveComparison:UseSystem")}
          </Button>
        ) : null}
      </PermissionGuard>
      {state === "stated" || state === "system" || state === "stale" ? (
        <PermissionGuard policy={AttendancePermissions.Corrections.Revoke}>
          <Button size="sm" variant="ghost" disabled={busy} onClick={undo}>
            {L("App::LeaveComparison:Revoke")}
          </Button>
        </PermissionGuard>
      ) : null}
    </div>
  );
}

const col = createAbpColumns<ComparisonRow>();

/** 四个时长列同宽、同右对齐：HR 横着比企微、系统、差值与计入，各列宽窄不一时数字一行行错开，看着是斜的。 */
const DURATION_COLUMN = { align: "right" as const, className: "w-32 min-w-32" };

function buildColumns(): TableColumnDef<ComparisonRow>[] {
  return [
    col.display({ id: "employee", header: columnHeader("App::SummaryEmployee"), meta: CELL_TRIGGER_META, cell: ({ row }) => <EmployeeCell row={row.original} /> }),
    col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
    col.text("departmentName", "App::SummaryDepartment", { enableSorting: false }),
    col.display({ id: "span", header: columnHeader("App::LeaveComparison:Span"), cell: ({ row }) => <SpanCell row={row.original} /> }),
    col.display({ id: "statedText", header: columnHeader("App::LeaveComparison:Stated"), meta: DURATION_COLUMN, cell: ({ row }) => <span className="whitespace-nowrap tabular-nums">{row.original.statedText}</span> }),
    col.display({ id: "systemMinutes", header: columnHeader("App::LeaveComparison:System"), meta: DURATION_COLUMN, cell: ({ row }) => <MinutesCell minutes={row.original.systemMinutes} /> }),
    col.display({ id: "diffMinutes", header: columnHeader("App::LeaveComparison:Diff"), meta: DURATION_COLUMN, cell: ({ row }) => <MinutesCell minutes={row.original.diffMinutes} signed /> }),
    col.display({ id: "countedMinutes", header: columnHeader("App::LeaveComparison:Counted"), meta: DURATION_COLUMN, cell: ({ row }) => <MinutesCell minutes={row.original.countedMinutes} /> }),
    col.display({ id: "basis", header: columnHeader("App::LeaveComparison:Basis"), meta: { className: "min-w-72 max-w-md whitespace-normal" }, cell: ({ row }) => <BasisCell row={row.original} /> }),
    col.display({ id: "state", header: columnHeader("App::LeaveComparison:State"), cell: ({ row }) => <StateCell row={row.original} /> }),
    col.display({ id: "actions", header: columnHeader("App::LeaveComparison:Actions"), meta: { align: "right" }, cell: ({ row }) => <ActionsCell row={row.original} /> }),
  ];
}

const COLUMNS = buildColumns();

/** 单天待确认张数，页签角标与工作台卡片共用同一个查询。跨天的请假按系统计，不需要确认。 */
export function useLeaveComparisonPending(code: string): number | undefined {
  const data = useGetApiAttendancePeriodsCodeLeaveComparisons(code, { Tab: COMPARISON_TAB.SingleDay, MaxResultCount: 1 }).data;
  return data ? (data.singleDayPending ?? 0) : undefined;
}

export function LeaveComparisonTab(props: { code: string }) {
  const L = useLocalization();
  const { code } = props;
  const departmentOptions = useDepartmentOptions();
  const canDecide = usePermission(AttendancePermissions.Corrections.Create);
  const refresh = useRefreshComparisons(code);
  const showBackendError = useBackendErrorToast();
  const decide = usePostApiAttendancePeriodsCodeLeaveComparisonsLeaveRequestIdDecide();
  const [batching, setBatching] = useState(false);

  const service = useMemo(
    () =>
      createCrudService({
        useList: createComparisonListHook(code),
        listKey: () => getGetApiAttendancePeriodsCodeLeaveComparisonsQueryKey(code),
        policy: AttendancePermissions.Periods.Default,
        supportsFilter: true,
      }),
    [code],
  );

  const t = useAbpTable(service, {
    defaultPageSize: 50,
    columns: COLUMNS,
    selectable: canDecide,
    query: { defaults: { DepartmentId: "", IncludeSubDepartments: "", Status: "" } },
  });
  const { getSelectedRows, clearSelection } = t;

  /** 勾选的单逐张选同一边；已经是这一边的跳过，不重复留痕。中途失败就停，已选的保留。 */
  const decideSelected = async (side: number) => {
    const target = side === DURATION_SIDE.Stated ? "stated" : "system";
    const rows = (getSelectedRows() as ComparisonRow[]).filter((row) => row.leaveRequestId && comparisonState(row) !== target);
    setBatching(true);
    let done = 0;
    try {
      for (const row of rows) {
        await decide.mutateAsync({ code, leaveRequestId: row.leaveRequestId as string, data: { side: side as 0 | 1 } });
        done++;
      }
      toast.success(L("App::LeaveComparison:BatchDone", done));
      clearSelection();
    } catch (error) {
      showBackendError(error);
    } finally {
      setBatching(false);
      await refresh();
    }
  };

  return (
    <div className="space-y-3">
      <p className="max-w-3xl text-sm text-muted-foreground">{L("App::LeaveComparison:SingleDayHint")}</p>
      <t.Table empty={L("App::LeaveComparison:Empty")}>
        <t.QueryForm>
          <t.queryForm.AppField name="Status">
            {(field) => (
              <field.SelectField
                label={L("App::LeaveComparison:State")}
                options={[
                  { value: "", label: L("App::All") },
                  { value: String(COMPARISON_STATUS.Pending), label: L("App::LeaveComparison:Pending") },
                  { value: String(COMPARISON_STATUS.Decided), label: L("App::LeaveComparison:Decided") },
                ]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="DepartmentId">
            {(field) => (
              <field.ComboboxField label={L("App::SummaryDepartment")} options={departmentOptions} placeholder={L("App::All")} />
            )}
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
        <t.BulkBar>
          <Button size="sm" variant="outline" disabled={batching} onClick={() => decideSelected(DURATION_SIDE.Stated)}>
            {L("App::LeaveComparison:UseStated")}
          </Button>
          <Button size="sm" variant="outline" disabled={batching} onClick={() => decideSelected(DURATION_SIDE.System)}>
            {L("App::LeaveComparison:UseSystem")}
          </Button>
        </t.BulkBar>
      </t.Table>
    </div>
  );
}
