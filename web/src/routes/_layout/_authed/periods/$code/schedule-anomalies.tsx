import { useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { type keepPreviousData, useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { CalendarCheck, Download } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import { usePostApiAttendanceRecalculationRuns } from "@/api/endpoints/recalculation/recalculation";
import {
  getGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDatesQueryKey,
  getGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDayQueryKey,
  getGetApiAttendancePeriodsCodeScheduleAnomaliesPeopleQueryKey,
  getGetApiAttendancePeriodsCodeScheduleAnomaliesSummaryQueryKey,
  useGetApiAttendancePeriodsCodeScheduleAnomaliesPeople,
  useGetApiAttendancePeriodsCodeScheduleAnomaliesSummary,
} from "@/api/endpoints/schedule-anomaly/schedule-anomaly";
import type {
  JcStackAttendanceScheduleScheduleAnomalyGroupDto as GroupRow,
  JcStackAttendanceScheduleScheduleAnomalyPersonDto as Person,
  JcStackAttendanceScheduleScheduleAnomalySummaryDto as Summary,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { CELL_TRIGGER_META, cellTrigger } from "@/components/attendance/cell-trigger";
import { scheduleAnomalyExportUrl } from "@/components/attendance/download";
import { useAttendanceGroupOptions, useDepartmentOptions } from "@/components/attendance/lookups";
import { toDateInput } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import { OffScheduleTab } from "@/routes/_layout/_authed/periods/$code/-off-schedule-tab";
import { PersonScheduleDialog } from "@/routes/_layout/_authed/periods/$code/-person-schedule-dialog";
import { RecalculationProgress } from "@/routes/_layout/_authed/periods/$code/-recalculate";
import { ScheduleBatchDialog } from "@/routes/_layout/_authed/periods/$code/-schedule-batch-dialog";
import {
  ANOMALY_KIND,
  type AnomalyKind,
  rangeText,
} from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";
import { DAY_KIND_KEYS } from "@/routes/_layout/_authed/schedules/-roster";

/** 排班要写例外排班（排班权限）、写完要重算（重算权限）；查看只要周期与打卡记录权限。 */
export const Route = createFileRoute("/_layout/_authed/periods/$code/schedule-anomalies")({
  beforeLoad: requirePermission([
    AttendancePermissions.Periods.Default,
    AttendancePermissions.Punches.Default,
  ]),
  component: ScheduleAnomaliesPage,
});

const TAB = { Summary: "summary", OffSchedule: "off-schedule", ShiftMismatch: "shift-mismatch" } as const;

function ScheduleAnomaliesPage() {
  const { code } = Route.useParams();
  return <ScheduleAnomalies key={code} code={code} />;
}

function ScheduleAnomalies({ code }: { code: string }) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const summary = useGetApiAttendancePeriodsCodeScheduleAnomaliesSummary(code);
  const [tab, setTab] = useState<string>(TAB.Summary);
  const [opened, setOpened] = useState<{ person: Person; kind: AnomalyKind } | null>(null);
  const openOffSchedule = useCallback((person: Person) => setOpened({ person, kind: ANOMALY_KIND.OffSchedule }), []);
  const openMismatch = useCallback((person: Person) => setOpened({ person, kind: ANOMALY_KIND.ShiftMismatch }), []);

  const [runId, setRunId] = useState<string | null>(null);
  const [failedRecalc, setFailedRecalc] = useState<{ from: string; to: string; employeeIds: string[] } | null>(null);
  const startRunAsync = usePostApiAttendanceRecalculationRuns().mutateAsync;

  const refreshLists = useCallback(async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeScheduleAnomaliesSummaryQueryKey(code) }),
      queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeScheduleAnomaliesPeopleQueryKey(code) }),
      queryClient.invalidateQueries({
        queryKey: getGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDatesQueryKey(code),
      }),
      queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDayQueryKey(code) }),
    ]);
  }, [queryClient, code]);

  const recalculate = useCallback(
    async (from: string, to: string, employeeIds: string[]) => {
      setFailedRecalc(null);
      try {
        const run = await startRunAsync({ data: { from, to, employeeIds } });
        if (run.id) setRunId(run.id);
      } catch {
        setFailedRecalc({ from, to, employeeIds });
      }
    },
    [startRunAsync],
  );

  // 例外排班写入时后端已重排排班行，名单先刷一次；日结果要等重算，进度卡落到终态再刷一次
  const onScheduled = useCallback(
    async (employeeIds: string[], dates: string[]) => {
      toast.success(L("App::OffSchedule:Scheduled", employeeIds.length));
      await refreshLists();
      const sorted = [...dates].sort();
      await recalculate(sorted[0], sorted[sorted.length - 1], employeeIds);
    },
    [L, refreshLists, recalculate],
  );

  const onRunSettled = useCallback(async () => {
    await refreshLists();
    toast.success(L("App::OffSchedule:RecalcDone"));
  }, [L, refreshLists]);

  const data = summary.data;
  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::ScheduleAnomaly:Title")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">
            {code} · {L("App::ScheduleAnomaly:RangeHint")}
          </p>
        </div>
        <div className="flex items-center gap-3">
          {/* 不带 download：错误响应没有 content-disposition，交给浏览器按内容类型展示 */}
          <Button asChild variant="outline" size="sm">
            <a href={scheduleAnomalyExportUrl(code)}>
              <Download width={14} height={14} />
              {L("App::IssueExport")}
            </a>
          </Button>
          <Link
            to="/periods/$code"
            params={{ code }}
            className="text-sm text-muted-foreground underline-offset-4 hover:underline"
          >
            {L("App::BackToWorkbench")}
          </Link>
        </div>
      </div>

      <div className="space-y-1 rounded-xl border bg-card p-4 text-sm">
        <p>{L("App::OffSchedule:RuleTitle")}</p>
        <ul className="list-disc space-y-1 pl-5 text-muted-foreground">
          <li>{L("App::ScheduleAnomaly:RuleOffSchedule")}</li>
          <li>{L("App::ScheduleAnomaly:RuleMismatch")}</li>
          <li>{L("App::ScheduleAnomaly:RuleHandle")}</li>
        </ul>
      </div>

      {failedRecalc ? (
        <Alert variant="destructive">
          <AlertDescription className="flex flex-wrap items-center gap-3">
            <span>{L("App::OffSchedule:RecalcFailed")}</span>
            <Button
              variant="outline"
              size="sm"
              onClick={() => void recalculate(failedRecalc.from, failedRecalc.to, failedRecalc.employeeIds)}
            >
              {L("App::OffSchedule:RecalcRetry")}
            </Button>
          </AlertDescription>
        </Alert>
      ) : null}

      {runId ? <RecalculationProgress runId={runId} onSettled={onRunSettled} /> : null}

      {summary.isError ? (
        <p className="text-sm text-status-error">{L("App::OffSchedule:LoadFailed")}</p>
      ) : !data ? (
        <Skeleton className="h-40 w-full" />
      ) : (
        <Tabs value={tab} onValueChange={setTab}>
          <TabsList className="h-auto flex-wrap">
            <TabsTrigger value={TAB.Summary}>{L("App::OffSchedule:SummaryTab")}</TabsTrigger>
            <TabsTrigger value={TAB.OffSchedule} className="gap-1.5">
              {L("App::ScheduleAnomaly:OffSchedule")}
              <StatusBadge status="warning" className="tabular-nums">
                {L("App::ScheduleAnomaly:People", data.offSchedulePeople ?? 0)}
              </StatusBadge>
            </TabsTrigger>
            <TabsTrigger value={TAB.ShiftMismatch} className="gap-1.5">
              {L("App::ScheduleAnomaly:ShiftMismatch")}
              <StatusBadge status="error" className="tabular-nums">
                {L("App::ScheduleAnomaly:People", data.shiftMismatchPeople ?? 0)}
              </StatusBadge>
            </TabsTrigger>
          </TabsList>
          <TabsContent value={TAB.Summary}>
            <GroupSummary summary={data} />
          </TabsContent>
          <TabsContent value={TAB.OffSchedule}>
            <OffScheduleTab code={code} onOpenPerson={openOffSchedule} onScheduled={onScheduled} onChanged={refreshLists} />
          </TabsContent>
          <TabsContent value={TAB.ShiftMismatch}>
            <MismatchTable code={code} onOpenPerson={openMismatch} onScheduled={onScheduled} />
          </TabsContent>
        </Tabs>
      )}

      <PersonScheduleDialog
        code={code}
        person={opened?.person ?? null}
        kind={opened?.kind ?? ANOMALY_KIND.OffSchedule}
        onOpenChange={(open) => {
          if (!open) setOpened(null);
        }}
        onScheduled={onScheduled}
      />
    </section>
  );
}

const Count = (props: { people: number | undefined; days: number | undefined }) => {
  const L = useLocalization();
  return (props.people ?? 0) === 0 ? (
    <span className="text-muted-foreground">—</span>
  ) : (
    <span className="tabular-nums">{L("App::ScheduleAnomaly:PeopleDays", props.people ?? 0, props.days ?? 0)}</span>
  );
};

function GroupNameCell(props: { row: GroupRow }) {
  const L = useLocalization();
  return <span>{props.row.noSchedule ? L("App::OffSchedule:NoSchedule") : props.row.groupName}</span>;
}

type GroupTableRow = GroupRow & { id?: string };
const groupCol = createAbpColumns<GroupTableRow>();
const groupColumns: TableColumnDef<GroupTableRow>[] = [
  groupCol.display({
    id: "group",
    header: columnHeader("App::OffSchedule:Group"),
    cell: ({ row }) => <GroupNameCell row={row.original} />,
  }),
  groupCol.display({
    id: "offSchedule",
    header: columnHeader("App::ScheduleAnomaly:OffSchedule"),
    cell: ({ row }) => <Count people={row.original.offSchedulePeople} days={row.original.offScheduleDays} />,
  }),
  groupCol.display({
    id: "shiftMismatch",
    header: columnHeader("App::ScheduleAnomaly:ShiftMismatch"),
    cell: ({ row }) => <Count people={row.original.shiftMismatchPeople} days={row.original.shiftMismatchDays} />,
  }),
  groupCol.display({
    id: "people",
    header: columnHeader("App::ScheduleAnomaly:PeopleTotal"),
    meta: { align: "right" },
    cell: ({ row }) => <span className="tabular-nums">{row.original.people}</span>,
  }),
];

/** 汇总一次拿全，这里按页切给表格：分页脚注与真实行数一致。 */
function createGroupListHook(rows: GroupTableRow[]) {
  return function useGroupList(params: ListParams) {
    const skip = Number(params.SkipCount ?? 0);
    const take = Number(params.MaxResultCount ?? rows.length);
    return {
      isPending: false,
      isFetching: false,
      isError: false,
      data: { items: rows.slice(skip, skip + take), totalCount: rows.length },
    };
  };
}

function GroupSummary(props: { summary: Summary }) {
  const L = useLocalization();
  const rows = useMemo(
    () => (props.summary.groups ?? []).map((g, i): GroupTableRow => ({ ...g, id: `${g.attendanceGroupId ?? "none"}-${i}` })),
    [props.summary],
  );
  const service = useMemo(
    () =>
      createCrudService({
        useList: createGroupListHook(rows),
        listKey: () => getGetApiAttendancePeriodsCodeScheduleAnomaliesSummaryQueryKey(),
        policy: AttendancePermissions.Punches.Default,
        supportsFilter: false,
      }),
    [rows],
  );
  const t = useAbpTable(service, { defaultPageSize: 50, columns: groupColumns });
  return <t.Table empty={L("App::ScheduleAnomaly:Empty")} />;
}

type PersonRow = Person & { id?: string };
const personCol = createAbpColumns<PersonRow>();

function ScheduleCell(props: { row: PersonRow }) {
  const L = useLocalization();
  const labels = [
    ...new Set(
      (props.row.days ?? []).map((day) =>
        day.scheduleKind == null
          ? L("App::OffSchedule:NoSchedule")
          : day.scheduleKind === 0 && day.shiftName
            ? day.shiftName
            : L(DAY_KIND_KEYS[day.scheduleKind] ?? String(day.scheduleKind)),
      ),
    ),
  ];
  return <span>{labels.join("、")}</span>;
}

function DatesCell(props: { row: PersonRow }) {
  const L = useLocalization();
  const dates = (props.row.days ?? []).map((day) => toDateInput(day.date));
  return (
    <span className="tabular-nums">
      {rangeText(dates)}
      <span className="ml-1 text-muted-foreground">{L("App::ScheduleAnomaly:Days", dates.length)}</span>
    </span>
  );
}

function personColumns(onOpen: (person: Person) => void): TableColumnDef<PersonRow>[] {
  return [
    personCol.display({
      id: "employeeName",
      header: columnHeader("App::OffSchedule:Name"),
      // 点人名打开个人排班日历：一个人要排几种班时在那里逐天选
      meta: CELL_TRIGGER_META,
      cell: ({ row }) => (
        <button
          type="button"
          {...cellTrigger}
          className={`text-left underline-offset-4 hover:underline ${cellTrigger.className}`}
          onClick={() => onOpen(row.original)}
        >
          {row.original.employeeName}
        </button>
      ),
    }),
    personCol.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
    personCol.text("departments", "App::SummaryDepartment", { enableSorting: false }),
    personCol.text("attendanceGroupName", "App::OffSchedule:Group", { enableSorting: false }),
    personCol.display({
      id: "schedule",
      header: columnHeader("App::ScheduleAnomaly:Schedule"),
      cell: ({ row }) => <ScheduleCell row={row.original} />,
    }),
    personCol.display({
      id: "dates",
      header: columnHeader("App::ScheduleAnomaly:Dates"),
      cell: ({ row }) => <DatesCell row={row.original} />,
    }),
  ];
}

function createMismatchListHook(code: string) {
  return function usePeopleList(params: ListParams, options?: { query?: { placeholderData?: typeof keepPreviousData } }) {
    const query = useGetApiAttendancePeriodsCodeScheduleAnomaliesPeople(
      code,
      {
        Kind: ANOMALY_KIND.ShiftMismatch,
        Filter: params.Filter ? String(params.Filter) : undefined,
        DepartmentId: params.DepartmentId ? String(params.DepartmentId) : undefined,
        AttendanceGroupId: params.AttendanceGroupId ? String(params.AttendanceGroupId) : undefined,
        SkipCount: params.SkipCount,
        MaxResultCount: params.MaxResultCount,
      },
      { query: { placeholderData: options?.query?.placeholderData } },
    );
    const items = useMemo(
      () => (query.data?.items ?? []).map((row): PersonRow => ({ ...row, id: row.employeeId })),
      [query.data],
    );
    return { ...query, data: { items, totalCount: query.data?.totalCount ?? 0 } };
  };
}

/** 「班次与打卡不符」一人一行：一个人常连续十几天，按日期分会把一个人拆进很多 tab。 */
function MismatchTable(props: {
  code: string;
  onOpenPerson: (person: Person) => void;
  onScheduled: (employeeIds: string[], dates: string[]) => Promise<void>;
}) {
  const L = useLocalization();
  const departmentOptions = useDepartmentOptions();
  const groupOptions = useAttendanceGroupOptions();
  // 写例外排班之后要自动重算，两个权限缺一个都只能做一半，所以勾选列与按钮一起按两个权限显示
  const canSchedule = usePermission([
    AttendancePermissions.Schedules.Generate,
    AttendancePermissions.Calculation.Recalculate,
  ]);
  const [dialogPeople, setDialogPeople] = useState<Person[]>([]);
  const [dialogOpen, setDialogOpen] = useState(false);
  const { code, onOpenPerson } = props;
  const service = useMemo(
    () =>
      createCrudService({
        useList: createMismatchListHook(code),
        listKey: () => getGetApiAttendancePeriodsCodeScheduleAnomaliesPeopleQueryKey(code),
        policy: AttendancePermissions.Punches.Default,
        supportsFilter: true,
      }),
    [code],
  );
  const columns = useMemo(() => personColumns(onOpenPerson), [onOpenPerson]);
  const t = useAbpTable(service, {
    defaultPageSize: 50,
    columns,
    selectable: canSchedule,
    query: { defaults: { DepartmentId: "", AttendanceGroupId: "" } },
  });
  const { getSelectedRows, clearSelection } = t;
  const openDialog = useCallback(() => {
    setDialogPeople(getSelectedRows());
    setDialogOpen(true);
  }, [getSelectedRows]);

  return (
    <>
      <t.Table
        empty={L("App::ScheduleAnomaly:Empty")}
        pageSizes={[20, 50, 100, 200]}
        searchPlaceholder={L("App::OffSchedule:SearchPlaceholder")}
      >
        <t.QueryForm>
          <t.queryForm.AppField name="DepartmentId">
            {(field) => (
              <field.ComboboxField label={L("App::SummaryDepartment")} options={departmentOptions} placeholder={L("App::All")} />
            )}
          </t.queryForm.AppField>
          <t.queryForm.AppField name="AttendanceGroupId">
            {(field) => (
              <field.ComboboxField label={L("App::OffSchedule:Group")} options={groupOptions} placeholder={L("App::All")} />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
        <t.BulkBar>
          <Button size="sm" onClick={openDialog}>
            <CalendarCheck width={14} height={14} />
            {L("App::OffSchedule:ScheduleAction")}
          </Button>
        </t.BulkBar>
      </t.Table>

      <ScheduleBatchDialog
        open={dialogOpen}
        onOpenChange={setDialogOpen}
        kind={ANOMALY_KIND.ShiftMismatch}
        people={dialogPeople}
        onScheduled={async (employeeIds, dates) => {
          clearSelection();
          await props.onScheduled(employeeIds, dates);
        }}
      />
    </>
  );
}
