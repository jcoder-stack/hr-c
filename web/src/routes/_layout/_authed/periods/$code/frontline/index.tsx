import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { ChevronRight, Download, Settings2, Table2, TriangleAlert, Upload } from "lucide-react";
import { createContext, useCallback, useContext, useMemo, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getGetApiAttendancePeriodsCodeFrontlineReconcileQueryKey,
  useGetApiAttendancePeriodsCodeFrontlineReconcile,
} from "@/api/endpoints/frontline-reconcile/frontline-reconcile";
import { useGetApiAttendancePeriodsCodeFrontlineWorkbench } from "@/api/endpoints/frontline-workbench/frontline-workbench";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import { useGetApiAttendancePeriodsCodeOvertimeReviews } from "@/api/endpoints/overtime-review/overtime-review";
import type {
  JcStackAttendanceImportImportBatchDto as ImportBatch,
  JcStackAttendanceSettlementFrontlineCompareItems as CompareItems,
  JcStackAttendanceSettlementFrontlineReconcileResultDto as Result,
  JcStackAttendanceSettlementFrontlineWorkbenchPersonDto as WorkbenchPerson,
} from "@/api/models";
import { ABOVE_CELL_TRIGGER, CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { ReviewProgress } from "@/components/attendance/review-progress";
import { requirePermission } from "@/auth";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { frontlineWorkbenchExportUrl } from "@/components/attendance/download";
import { toDateInput } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { cn } from "@/lib/utils";
import { Label } from "@/components/ui/label";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { ImportDialog } from "@/routes/_layout/_authed/imports/-import-dialog";
import { IMPORT_BATCH_STATUS, IMPORT_KIND } from "@/routes/_layout/_authed/imports/-imports";
import { EmployeeDaySheet } from "@/routes/_layout/_authed/periods/$code/-employee-period-view";
import { DepartmentSheetsPanel } from "@/routes/_layout/_authed/periods/$code/frontline/-department-sheets";
import { type DayTarget, FrontlineDaySheet } from "@/routes/_layout/_authed/periods/$code/frontline/-day-sheet";
import { FrontlinePersonPanel, PersonNav, personSubtitle } from "@/routes/_layout/_authed/periods/$code/frontline/-person-view";
import { leafDepartments } from "@/routes/_layout/_authed/periods/$code/-overtime-review";
import { MONTH_SOURCE_KEYS, MonthFigure, overtimeMonth, twoWay } from "@/routes/_layout/_authed/periods/$code/frontline/-month-figure";
import { OvertimeTab } from "@/routes/_layout/_authed/periods/$code/frontline/-overtime-tab";
import {
  ALL,
  BatchLink,
  COMPARE_DENSITY,
  STICKY_TWO_ROW_HEAD,
  DayTable,
  FilesInUse,
  type SheetOpener,
  SheetOpenerContext,
  SheetTable,
  UnmatchedTable,
  useLocalTable,
  EmployeeLink,
} from "@/routes/_layout/_authed/periods/$code/frontline/-reconcile-parts";
import { refreshFrontline } from "@/routes/_layout/_authed/periods/$code/frontline/-refresh";
import {
  FRONTLINE_PAY_TYPES,
  filterWorkbenchPeople,
  LEAVE_CAUSE_KEYS,
  LEAVE_CAUSES,
  LEAVE_ISSUES,
  leaveCause,
  monthOdd,
  OVERTIME_THREE_WAY,
  REGULAR_CAUSE_KEYS,
  REGULAR_CAUSES,
  REGULAR_ISSUES,
  regularCause,
  tabRows,
  tabTile,
  WORKBENCH_TABS,
  type WorkbenchTab,
} from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";
import { COMPARE_ITEM_KEYS, type DayRow, hasItem, readCompareItems, writeCompareItems } from "@/routes/_layout/_authed/reconcile/-frontline";

/** 从旧的加班明细、一线人员对账跳来时带上标签，加班标签还可带上那一天与那个人。 */
const searchSchema = z.object({
  tab: z.enum(WORKBENCH_TABS).optional().catch(undefined),
  date: z.string().optional().catch(undefined),
  filter: z.string().optional().catch(undefined),
  /** 正班、请假标签：系统一侧的原因与只看的人；加班标签：状态筛选。 */
  cause: z.string().optional().catch(undefined),
  person: z.string().optional().catch(undefined),
  state: z.string().optional().catch(undefined),
});

/** 看工作台只要周期查看权限；以谁为准要新建纠正权限，解除要作废纠正权限，导入文员表要导入权限。 */
export const Route = createFileRoute("/_layout/_authed/periods/$code/frontline/")({
  validateSearch: searchSchema,
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: FrontlineWorkbenchPage,
});

function FrontlineWorkbenchPage() {
  const L = useLocalization();
  const { code } = Route.useParams();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const queryClient = useQueryClient();
  const tab: WorkbenchTab = search.tab ?? "summary";

  const [compareItems, setCompareItems] = useState(() => readCompareItems());
  const params = useMemo(() => ({ compareItems: compareItems as CompareItems }), [compareItems]);
  const period = useGetApiAttendancePeriodsCode(code).data;
  const workbench = useGetApiAttendancePeriodsCodeFrontlineWorkbench(code, params);
  const frontline = useGetApiAttendancePeriodsCodeFrontlineReconcile(code, params);
  const result = (frontline.data?.files ?? []).length > 0 ? frontline.data : null;

  // 选择、解除就地改对账结果的缓存，不必为每次选择重新比一遍；工作台的数另取
  const setResult = useCallback(
    (r: Result) => {
      queryClient.setQueryData(getGetApiAttendancePeriodsCodeFrontlineReconcileQueryKey(code, params), r);
      void workbench.refetch();
    },
    [queryClient, code, params, workbench.refetch],
  );

  const [day, setDay] = useState<DayTarget | null>(null);
  const [person, setPerson] = useState<string | null>(null);
  const [correcting, setCorrecting] = useState<DayTarget | null>(null);
  const opener = useMemo<SheetOpener>(
    () => ({
      openPerson: (employeeId) => setPerson(employeeId),
      openDay: (employeeId, date) => setDay({ employeeId, date }),
      openOvertimeReview: (row) => void navigate({ search: { tab: "overtime", date: row.day.date?.slice(0, 10), filter: row.weComAccount || row.name } }),
    }),
    [navigate],
  );
  const openDay = useCallback((employeeId: string, date: string) => setDay({ employeeId, date }), []);

  const [importOpen, setImportOpen] = useState(false);
  const [departmentSheetsOpen, setDepartmentSheetsOpen] = useState(false);
  const [failed, setFailed] = useState<ImportBatch[]>([]);
  const month = period?.dateFrom ? `${toDateInput(period.dateFrom).slice(0, 7)}-01` : undefined;
  const preset = useMemo(() => ({ kind: IMPORT_KIND.FrontlineSheet, month }), [month]);
  const summarizedAtUtc = period?.summarizedAtUtc;
  const navigateToWorkbench = useCallback(() => navigate({ to: "/periods/$code", params: { code } }), [navigate, code]);
  const onImported = useCallback(
    (batches: ImportBatch[]) => {
      setFailed(batches.filter((b) => b.status === IMPORT_BATCH_STATUS.Failed));
      void refreshFrontline(queryClient, code);
      // 文员加班与打卡一致的天在汇总时直接计入加班：已汇总过的周期要重新汇总，月报才跟上新导的文员表
      const imported = batches.some((b) => b.status === IMPORT_BATCH_STATUS.Imported && b.dryRun !== true);
      if (imported && summarizedAtUtc)
        toast.info(L("App::FrontlineSheet:ImportedNeedsSummary"), {
          action: { label: L("App::BulkImport:OpenWorkbench"), onClick: () => void navigateToWorkbench() },
        });
    },
    [queryClient, code, summarizedAtUtc, L, navigateToWorkbench],
  );

  const people = result?.people ?? [];
  const regularRows = useMemo(() => tabRows(people, REGULAR_ISSUES), [people]);
  const leaveRows = useMemo(() => tabRows(people, LEAVE_ISSUES), [people]);
  const pendingOf = (rows: { state: string }[]) => rows.filter((r) => r.state === "pending").length;
  const counts = workbench.data?.counts;

  const setTab = (next: string) => void navigate({ search: { tab: next as WorkbenchTab }, replace: true });
  // 综合标签里的标签跳过去：加班按账号筛这个人，正班、假勤按员工 Id 只看这个人
  const goTab = useCallback<GoTab>(
    (next, opts) =>
      void navigate({
        search: {
          tab: next,
          cause: opts?.cause,
          state: opts?.state,
          person: next !== "overtime" ? opts?.person?.employeeId : undefined,
          filter: next === "overtime" ? (opts?.person?.weComAccount || opts?.person?.name || undefined) : undefined,
        },
      }),
    [navigate],
  );
  const payTypeOf = useCallback(
    (employeeId: string) => {
      const pay = (workbench.data?.people ?? []).find((p) => p.employeeId === employeeId)?.payType;
      return pay != null ? L(PAY_TYPE_KEYS[pay] ?? String(pay)) : undefined;
    },
    [workbench.data, L],
  );
  const personName = (employeeId: string | undefined) => (workbench.data?.people ?? []).find((p) => p.employeeId === employeeId)?.name ?? "";
  const notImported = frontline.data && !result ? <p className="text-sm text-muted-foreground">{L("App::Frontline:NotImported")}</p> : null;
  const loading = frontline.isPending ? <Skeleton className="h-40 w-full" /> : null;
  const tabBadge = (n: number | undefined, unit: "People" | "Days") =>
    n === undefined ? null : (
      <StatusBadge status={n > 0 ? "warning" : "success"} className="tabular-nums">
        {L(`App::FrontlineWorkbench:${unit}`, n)}
      </StatusBadge>
    );
  // 与加班标签默认范围（一线三类）同口径，徽标数与标签里「待核对」一致
  const overtimePendingDays = workbench.data
    ? (workbench.data.people ?? []).filter((p) => FRONTLINE_PAY_TYPES.includes(p.payType ?? 0)).reduce((sum, p) => sum + (p.overtimePending ?? 0), 0)
    : undefined;

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="space-y-1">
          <h1 className="text-2xl font-normal">{L("App::FrontlineWorkbench:Title")}</h1>
          <p className="flex flex-wrap items-center gap-x-1.5 gap-y-1 text-sm text-muted-foreground tabular-nums">
            {[
              code,
              period ? `${toDateInput(period.dateFrom)} – ${toDateInput(period.dateTo)}` : "",
              ...(workbench.data?.scope ?? []).map((s) => `${L(PAY_TYPE_KEYS[s.payType ?? 0])} ${s.count ?? 0}`),
            ]
              .filter(Boolean)
              .join(" · ")}
          </p>
        </div>
        <div className="flex items-center gap-3">
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button type="button" variant="outline" disabled={!month} onClick={() => setImportOpen(true)}>
              <Upload width={14} height={14} />
              {L("App::Frontline:Import")}
            </Button>
          </PermissionGuard>
          <Button variant="outline" onClick={() => window.location.assign(frontlineWorkbenchExportUrl(code, "summary", compareItems))}>
            <Download width={14} height={14} />
            {L("App::IssueExport")}
          </Button>
          <Button variant="outline" onClick={() => setDepartmentSheetsOpen(true)}>
            <Table2 width={14} height={14} />
            {L("App::DepartmentSheets:Open")}
          </Button>
          <Link to="/periods/$code" params={{ code }} className="whitespace-nowrap text-sm text-muted-foreground underline-offset-4 hover:underline">
            {L("App::BackToWorkbench")}
          </Link>
        </div>
      </div>

      {failed.length > 0 ? (
        <ul className="space-y-1 text-sm">
          {failed.map((b) => (
            <li key={b.id}>
              <StatusBadge status="error">{L("App::Frontline:ImportFailed", b.fileName ?? "")}</StatusBadge>{" "}
              <span className="text-muted-foreground">{b.failureMessage}</span>{" "}
              {b.id ? <BatchLink id={b.id}>{L("App::BulkImport:Open")}</BatchLink> : null}
            </li>
          ))}
        </ul>
      ) : null}
      {result?.summaryOutdated ? (
        <Alert>
          <TriangleAlert width={16} height={16} />
          <AlertDescription>{L("App::WeComReconcile:Outdated")}</AlertDescription>
        </Alert>
      ) : null}

      <SheetOpenerContext.Provider value={opener}>
        <Tabs value={tab} onValueChange={setTab}>
          <TabsList className="h-auto flex-wrap">
            <TabsTrigger value="summary" className="gap-1.5">
              {L("App::FrontlineWorkbench:SummaryTab")}
              {tabBadge(counts?.pendingPeople, "People")}
            </TabsTrigger>
            <TabsTrigger value="regular" className="gap-1.5">
              {L("App::FrontlineWorkbench:RegularTab")}
              {result ? tabBadge(pendingOf(regularRows), "Days") : null}
            </TabsTrigger>
            <TabsTrigger value="overtime" className="gap-1.5">
              {L("App::FrontlineWorkbench:OvertimeTab")}
              {tabBadge(overtimePendingDays, "Days")}
            </TabsTrigger>
            <TabsTrigger value="leave" className="gap-1.5">
              {L("App::FrontlineWorkbench:LeaveTab")}
              {result ? tabBadge(pendingOf(leaveRows), "Days") : null}
            </TabsTrigger>
            <TabsTrigger value="clerk" className="gap-1.5">
              {L("App::FrontlineWorkbench:ClerkTab")}
              <span className="tabular-nums text-muted-foreground">{counts?.clerkFileCount ?? 0}</span>
            </TabsTrigger>
          </TabsList>

          <TabsContent value="summary">
            {workbench.isPending ? (
              <Skeleton className="h-40 w-full" />
            ) : (
              <SummaryTab
                code={code}
                people={workbench.data?.people ?? []}
                regularRows={regularRows}
                leaveRows={leaveRows}
                onGo={goTab}
                compareItems={compareItems}
                onCompareItemsChange={(next) => {
                  setCompareItems(next);
                  writeCompareItems(next);
                }}
              />
            )}
          </TabsContent>
          <TabsContent value="regular">
            {loading}
            {notImported}
            {result ? (
              <DayTable
                code={code}
                result={result}
                rows={regularRows}
                onChange={setResult}
                kind="regular"
                payTypeOf={payTypeOf}
                cause={search.cause}
                person={search.person ? { employeeId: search.person, name: personName(search.person) } : undefined}
                onClearPerson={() => setTab("regular")}
              />
            ) : null}
          </TabsContent>
          <TabsContent value="overtime">
            {workbench.data ? (
              <OvertimeTab code={code} date={search.date} filter={search.filter} state={search.state} onOpenDay={openDay} />
            ) : null}
          </TabsContent>
          <TabsContent value="leave">
            {loading}
            {notImported}
            {result ? (
              <DayTable
                code={code}
                result={result}
                rows={leaveRows}
                onChange={setResult}
                kind="leave"
                payTypeOf={payTypeOf}
                cause={search.cause}
                person={search.person ? { employeeId: search.person, name: personName(search.person) } : undefined}
                onClearPerson={() => setTab("leave")}
                causeAction={(cause) =>
                  cause === "noslip" ? (
                    <Button size="sm" onClick={() => window.location.assign(frontlineWorkbenchExportUrl(code, "leave-chase", compareItems))}>
                      <Download width={14} height={14} />
                      {L("App::FrontlineWorkbench:ExportLeaveChase")}
                    </Button>
                  ) : null
                }
              />
            ) : null}
          </TabsContent>
          <TabsContent value="clerk" className="space-y-4">
            {loading}
            {notImported}
            {result ? (
              <>
                <FilesInUse files={result.files ?? []} refreshing={frontline.isFetching} onRefresh={() => void frontline.refetch()} />
                <SheetTable sheets={result.sheets ?? []} />
                <h3 className="text-sm font-medium">{L("App::Frontline:OnlyInSheet")}</h3>
                <UnmatchedTable rows={result.onlyInSheet ?? []} />
              </>
            ) : null}
          </TabsContent>
        </Tabs>
      </SheetOpenerContext.Provider>

      <Sheet open={person !== null} onOpenChange={(open) => (open ? undefined : setPerson(null))}>
        <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-5xl">
          {person ? (
            <>
              <SheetHeader className="flex-row items-start justify-between gap-3 px-4 pt-5 pr-12 pb-4">
                <div className="min-w-0 space-y-1">
                  <SheetTitle>{(workbench.data?.people ?? []).find((p) => p.employeeId === person)?.name ?? ""}</SheetTitle>
                  <SheetDescription>
                    {personSubtitle(
                      L,
                      code,
                      (workbench.data?.people ?? []).find((p) => p.employeeId === person),
                    )}
                  </SheetDescription>
                </div>
                <PersonNav code={code} employeeId={person} people={workbench.data?.people ?? []} onPerson={setPerson} />
              </SheetHeader>
              <div className="flex-1 overflow-y-auto px-4 pb-4">
                <FrontlinePersonPanel
                  code={code}
                  employeeId={person}
                  people={workbench.data?.people ?? []}
                  result={result}
                  onPerson={setPerson}
                  navInHeader
                  onOpenDay={setDay}
                  onResultChange={setResult}
                  onGo={(next, me) => {
                    setPerson(null);
                    goTab(next, { person: me });
                  }}
                />
              </div>
            </>
          ) : null}
        </SheetContent>
      </Sheet>

      <FrontlineDaySheet
        code={code}
        target={day}
        onOpenPerson={setPerson}
        result={result}
        onResultChange={setResult}
        onNavigate={setDay}
        onCorrect={(target) => {
          setDay(null);
          setCorrecting(target);
        }}
        onClose={() => setDay(null)}
      />
      {/* 在日复核里纠正后系统会后台重算；关掉时重新比一遍，差异与处理状态跟上 */}
      <EmployeeDaySheet
        code={code}
        target={correcting}
        onClose={() => {
          setCorrecting(null);
          void refreshFrontline(queryClient, code);
        }}
      />
      <DepartmentSheetsPanel code={code} compareItems={compareItems} open={departmentSheetsOpen} onOpenChange={setDepartmentSheetsOpen} />
      {importOpen ? <ImportDialog open={importOpen} onOpenChange={setImportOpen} preset={preset} onImported={onImported} /> : null}
    </section>
  );
}

type PersonRow = WorkbenchPerson & { id?: string };
const personCol = createAbpColumns<PersonRow>();

/** 跳到某个页签：可带上差异类、加班分类、只看某人。 */
export type GoTab = (tab: WorkbenchTab, opts?: { cause?: string; state?: string; person?: WorkbenchPerson }) => void;
const GoTabContext = createContext<GoTab>(() => {});

function PersonCell({ row }: { row: PersonRow }) {
  const L = useLocalization();
  const pay = row.payType != null ? L(PAY_TYPE_KEYS[row.payType] ?? String(row.payType)) : "";
  const meta = [row.weComAccount, leafDepartments(row.department), pay].filter(Boolean).join(" · ");
  return (
    <div className="whitespace-nowrap">
      <p className="flex items-center gap-0.5">
        <EmployeeLink employeeId={row.employeeId ?? ""} name={row.name} fill>
          <span className="font-medium">{row.name}</span>
        </EmployeeLink>
        <ChevronRight width={14} height={14} className="text-muted-foreground" aria-hidden />
      </p>
      <p className="text-[11px] text-muted-foreground">
        {meta}
        {row.notCompared ? ` · ${L("App::WeComReconcile:NotCompared")}` : ""}
      </p>
    </div>
  );
}

/** 待处理：每块一个标签，点了跳到那个页签、只看这个人；文员记了假、系统没假单的天另给一个标签。 */
function PendingTagsCell({ row }: { row: PersonRow }) {
  const L = useLocalization();
  const go = useContext(GoTabContext);
  const tags: [WorkbenchTab, string, number][] = [
    ["regular", "App::FrontlineWorkbench:RegularTab", row.regularPending ?? 0],
    ["overtime", "App::FrontlineWorkbench:OvertimeTab", row.overtimePending ?? 0],
    ["leave", "App::FrontlineWorkbench:LeaveTab", row.leavePending ?? 0],
  ];
  const slip = row.leaveSlipMissing ?? 0;
  const any = tags.some(([, , n]) => n > 0);
  return (
    <div className={cn("flex flex-wrap items-center gap-1", ABOVE_CELL_TRIGGER)}>
      {tags
        .filter(([, , n]) => n > 0)
        .map(([tab, key, n]) => (
          <button
            key={tab}
            type="button"
            className="rounded-full bg-status-warning/15 px-2 text-xs font-medium text-status-warning hover:bg-status-warning/25"
            onClick={() => go(tab, { person: row })}
          >
            {L(key)} {n}
          </button>
        ))}
      {slip > 0 ? (
        <button type="button" className="rounded-full bg-muted px-2 text-xs text-muted-foreground hover:bg-accent" onClick={() => go("leave", { person: row, cause: "noslip" })}>
          {L("App::FrontlineSummary:SlipMissing", slip)}
        </button>
      ) : null}
      {!any && slip === 0 ? (
        <StatusBadge status="success">{L((row.decidedDays ?? 0) > 0 ? "App::FrontlineSummary:AllDone" : "App::FrontlineSummary:NoDiff")}</StatusBadge>
      ) : null}
    </div>
  );
}

const SOURCE_HEAD = { align: "right" as const, className: "min-w-20" };
const FIRST_SOURCE = { align: "right" as const, className: "min-w-20 border-l border-border" };
const LAST_SOURCE = { align: "right" as const, className: "min-w-20 border-r border-border" };
const GROUP_HEAD = { align: "center" as const, className: "border-x border-border text-foreground" };

const SUMMARY_COLUMNS: TableColumnDef<PersonRow>[] = [
  personCol.display({ id: "person", header: columnHeader("App::FrontlineWorkbench:Person"), meta: CELL_TRIGGER_META, cell: ({ row }) => <PersonCell row={row.original} /> }),
  personCol.group({
    id: "regular",
    header: columnHeader("App::FrontlineWorkbench:RegularTab"),
    meta: GROUP_HEAD,
    columns: [
      personCol.display({
        id: "regularSystem",
        header: columnHeader("App::OvertimeThreeWay:SourceSystem"),
        meta: FIRST_SOURCE,
        cell: ({ row }) => {
          const { odd, delta } = twoWay(row.original.regularSystem, row.original.regularClerk);
          return <MonthFigure value={row.original.regularSystem ?? 0} odd={odd === "system"} delta={delta} />;
        },
      }),
      personCol.display({ id: "regularClerk", header: columnHeader("App::OvertimeThreeWay:SourceClerk"), meta: LAST_SOURCE, cell: ({ row }) => <MonthFigure value={row.original.regularClerk} /> }),
    ],
  }),
  personCol.group({
    id: "overtime",
    header: columnHeader("App::FrontlineWorkbench:OvertimeTab"),
    meta: GROUP_HEAD,
    columns: (["system", "request", "clerk"] as const).map((source, i) =>
      personCol.display({
        id: `overtime-${source}`,
        header: columnHeader(MONTH_SOURCE_KEYS[source]),
        meta: i === 0 ? FIRST_SOURCE : i === 2 ? LAST_SOURCE : SOURCE_HEAD,
        cell: ({ row }) => {
          const values = overtimeMonth(row.original);
          return <MonthFigure value={values[source]} odd={monthOdd(values) === source} />;
        },
      }),
    ),
  }),
  personCol.group({
    id: "leave",
    header: columnHeader("App::FrontlineWorkbench:LeaveTab"),
    meta: GROUP_HEAD,
    columns: [
      personCol.display({
        id: "leaveSystem",
        header: columnHeader("App::OvertimeThreeWay:SourceSystem"),
        meta: FIRST_SOURCE,
        cell: ({ row }) => {
          const { odd, delta } = twoWay(row.original.leaveSystem, row.original.leaveClerk);
          return <MonthFigure value={row.original.leaveSystem ?? 0} odd={odd === "system"} delta={delta} />;
        },
      }),
      personCol.display({ id: "leaveClerk", header: columnHeader("App::OvertimeThreeWay:SourceClerk"), meta: LAST_SOURCE, cell: ({ row }) => <MonthFigure value={row.original.leaveClerk} /> }),
    ],
  }),
  personCol.display({ id: "pendingTags", header: columnHeader("App::FrontlineSummary:Pending"), cell: ({ row }) => <PendingTagsCell row={row.original} /> }),
  personCol.display({ id: "progress", header: columnHeader("App::IssueReviewProgress"), cell: ({ row }) => <ProgressCell row={row.original} /> }),
];

/** 有差异的天里定过几天；没有差异的人写横线。 */
function ProgressCell({ row }: { row: PersonRow }) {
  const pending = row.pendingDays ?? 0;
  const decided = row.decidedDays ?? 0;
  return pending + decided === 0 ? <span className="text-muted-foreground">—</span> : <ReviewProgress done={decided} total={pending + decided} />;
}

type Tile = {
  tab: WorkbenchTab;
  pendingDays: number;
  people: number;
  causes: { label: string; count: number; go: { cause?: string; state?: string } }[];
  decided: number;
  total: number;
};

/** 一块的概况：待处理多少天、多少人，按原因分好的标签点了直接跳到那个页签筛好。 */
function SummaryTile({ tile }: { tile: Tile }) {
  const L = useLocalization();
  const go = useContext(GoTabContext);
  return (
    <div className="flex flex-col gap-2 rounded-xl border bg-card px-3.5 py-3">
      <div className="flex items-center gap-2">
        <h3 className="text-sm font-semibold">{L(TAB_TITLE[tile.tab])}</h3>
        <Button type="button" variant="ghost" size="sm" className="ml-auto h-7 px-2 text-primary" onClick={() => go(tile.tab)}>
          {L("App::FrontlineSummary:GoHandle")}
          <ChevronRight width={14} height={14} />
        </Button>
      </div>
      <p className="text-sm">
        <span className={cn("text-2xl font-semibold tabular-nums", tile.pendingDays > 0 ? "text-status-warning" : "text-status-success")}>{tile.pendingDays}</span>{" "}
        {L("App::FrontlineSummary:PendingDays")}
        <span className="text-xs text-muted-foreground"> · {L("App::FrontlineWorkbench:People", tile.people)}</span>
      </p>
      <div className="flex flex-wrap gap-1">
        {tile.causes.length > 0 ? (
          tile.causes.map((c) => (
            <button
              key={c.label}
              type="button"
              className="rounded-full border border-border bg-card px-2.5 text-xs hover:bg-muted"
              onClick={() => go(tile.tab, c.go)}
            >
              {c.label}
              <b className="ml-1 tabular-nums">{c.count}</b>
            </button>
          ))
        ) : (
          <span className="text-xs text-muted-foreground">{L("App::FrontlineSummary:NoCause")}</span>
        )}
      </div>
      <ReviewProgress done={tile.decided} total={tile.total} />
    </div>
  );
}

const TAB_TITLE: Record<string, string> = {
  regular: "App::FrontlineWorkbench:RegularTab",
  overtime: "App::FrontlineWorkbench:OvertimeTab",
  leave: "App::FrontlineWorkbench:LeaveTab",
};

const THREE_WAY_STATES: [number, string, string][] = [
  [OVERTIME_THREE_WAY.RequestDiffers, "requestDiffers", "App::OvertimeThreeWay:RequestDiffers"],
  [OVERTIME_THREE_WAY.ClerkDiffers, "clerkDiffers", "App::OvertimeThreeWay:ClerkDiffers"],
  [OVERTIME_THREE_WAY.SystemDiffers, "systemDiffers", "App::OvertimeThreeWay:SystemDiffers"],
  [OVERTIME_THREE_WAY.AllDiffer, "allDiffer", "App::OvertimeThreeWay:AllDiffer"],
  [OVERTIME_THREE_WAY.Unrequested, "unrequested", "App::OvertimeThreeWay:Unrequested"],
];

/** 汇总的关键字：姓名、账号、部门包含即可，同 filterWorkbenchPeople。 */
function matchPerson(row: PersonRow, keyword: string): boolean {
  return [row.name, row.weComAccount, row.department].some((v) => (v ?? "").includes(keyword));
}

/** 综合标签：三块概况 + 一人一行的月合计（系统在前、加班多一个申请），默认只看有待处理天的人；对比项收在右上的设置里。 */
function SummaryTab(props: {
  code: string;
  people: WorkbenchPerson[];
  regularRows: DayRow[];
  leaveRows: DayRow[];
  compareItems: number;
  onCompareItemsChange: (next: number) => void;
  onGo: GoTab;
}) {
  const L = useLocalization();
  const [state, setState] = useState<"pending" | "done" | typeof ALL>("pending");
  const [payType, setPayType] = useState(ALL);
  const rows = useMemo(
    () =>
      filterWorkbenchPeople(props.people, { pendingOnly: state === "pending", keyword: "", payType: payType === ALL ? undefined : Number(payType) })
        .filter((p) => state !== "done" || (p.pendingDays ?? 0) === 0)
        .map((p): PersonRow => ({ ...p, id: p.employeeId })),
    [props.people, state, payType],
  );
  const t = useLocalTable(rows, SUMMARY_COLUMNS, false, undefined, matchPerson);

  const overtimeCounts = useGetApiAttendancePeriodsCodeOvertimeReviews(
    props.code,
    { Frontline: true, Pending: true, ByEmployee: false, SkipCount: 0, MaxResultCount: 1 },
  ).data;
  const overtimeDecided = useGetApiAttendancePeriodsCodeOvertimeReviews(
    props.code,
    { Frontline: true, Decided: true, ByEmployee: false, SkipCount: 0, MaxResultCount: 1 },
  ).data;

  const tiles = useMemo<Tile[]>(() => {
    const causeTile = <C extends string>(tab: WorkbenchTab, rows: DayRow[], causeOf: (day: DayRow["day"]) => C, causes: readonly C[], keys: Record<C, string>): Tile => {
      const tile = tabTile(rows, causeOf, causes);
      return { tab, ...tile, causes: tile.causes.map((c) => ({ label: L(keys[c.cause]), count: c.count, go: { cause: c.cause } })) };
    };
    const frontline = props.people.filter((p) => FRONTLINE_PAY_TYPES.includes(p.payType ?? 0));
    const otPending = overtimeCounts?.totalCount ?? frontline.reduce((sum, p) => sum + (p.overtimePending ?? 0), 0);
    const otDecided = overtimeDecided?.totalCount ?? 0;
    const counts = new Map((overtimeCounts?.threeWayCounts ?? []).map((c) => [c.threeWay, c.count ?? 0]));
    return [
      causeTile("regular", props.regularRows, regularCause, REGULAR_CAUSES, REGULAR_CAUSE_KEYS),
      {
        tab: "overtime",
        pendingDays: otPending,
        people: frontline.filter((p) => (p.overtimePending ?? 0) > 0).length,
        causes: THREE_WAY_STATES.map(([threeWay, state, key]) => ({ label: L(key), count: counts.get(threeWay as never) ?? 0, go: { state } })).filter((c) => c.count > 0),
        decided: otDecided,
        total: otPending + otDecided,
      },
      causeTile("leave", props.leaveRows, leaveCause, LEAVE_CAUSES, LEAVE_CAUSE_KEYS),
    ];
  }, [L, props.people, props.regularRows, props.leaveRows, overtimeCounts, overtimeDecided]);

  return (
    <GoTabContext.Provider value={props.onGo}>
      <div className="space-y-3">
        <p className="max-w-3xl text-sm text-muted-foreground">{L("App::FrontlineSummary:Hint")}</p>
        <div className="grid gap-3 md:grid-cols-3">
          {tiles.map((tile) => (
            <SummaryTile key={tile.tab} tile={tile} />
          ))}
        </div>
        <div className={cn(STICKY_TWO_ROW_HEAD, COMPARE_DENSITY)}>
          <t.Table empty={L("App::Frontline:Empty")} searchPlaceholder={L("App::FrontlineWorkbench:SearchPerson")}>
            <t.Filters>
              <Select value={state} onValueChange={(v) => setState(v as typeof state)}>
                <SelectTrigger className="w-44" aria-label={L("App::Frontline:State")}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="pending">{L("App::FrontlineSummary:StatePending")}</SelectItem>
                  <SelectItem value="done">{L("App::FrontlineSummary:StateDone")}</SelectItem>
                  <SelectItem value={ALL}>{L("App::All")}</SelectItem>
                </SelectContent>
              </Select>
              <Select value={payType} onValueChange={setPayType}>
                <SelectTrigger className="w-36" aria-label={L("App::EmployeePayType")}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={ALL}>{L("App::AllPayTypes")}</SelectItem>
                  {FRONTLINE_PAY_TYPES.map((v) => (
                    <SelectItem key={v} value={String(v)}>
                      {L(PAY_TYPE_KEYS[v])}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <span className="text-sm text-muted-foreground">{L("App::FrontlineWorkbench:PairLegend", t.source.totalCount)}</span>
            </t.Filters>
            <t.Utility>
              <CompareItemsSettings value={props.compareItems} onChange={props.onCompareItemsChange} />
            </t.Utility>
          </t.Table>
        </div>
        <p className="text-xs text-muted-foreground">{L("App::FrontlineSummary:Legend")}</p>
      </div>
    </GoTabContext.Provider>
  );
}

function CompareItemsSettings(props: { value: number; onChange: (next: number) => void }) {
  const L = useLocalization();
  return (
    <Popover>
      <PopoverTrigger asChild>
        <Button type="button" size="sm" variant="outline" className="ml-auto gap-1.5">
          <Settings2 width={14} height={14} />
          {L("App::Frontline:CompareItems")}
          <span className="tabular-nums text-muted-foreground">
            {COMPARE_ITEM_KEYS.filter(([bit]) => hasItem(props.value, bit)).length} / {COMPARE_ITEM_KEYS.length}
          </span>
        </Button>
      </PopoverTrigger>
      <PopoverContent align="end" className="w-80 space-y-2 text-sm">
        <div className="space-y-2">
          {COMPARE_ITEM_KEYS.map(([bit, key]) => (
            <div key={bit} className="flex items-center gap-2">
              <Checkbox
                id={`frontline-compare-${bit}`}
                checked={hasItem(props.value, bit)}
                onCheckedChange={(checked) => props.onChange(checked === true ? props.value | bit : props.value & ~bit)}
              />
              <Label htmlFor={`frontline-compare-${bit}`}>{L(key)}</Label>
            </div>
          ))}
        </div>
        <p className="text-muted-foreground">{L("App::Frontline:CompareItemsHint")}</p>
      </PopoverContent>
    </Popover>
  );
}
