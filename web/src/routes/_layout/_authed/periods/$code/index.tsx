import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link, type LinkProps, useNavigate } from "@tanstack/react-router";
import { Check, ChevronDown, Clock, Download, TriangleAlert } from "lucide-react";
import { type ReactNode, useCallback, useEffect, useMemo, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getGetApiAttendancePeriodsCodeQueryKey,
  getGetApiAttendancePeriodsQueryKey,
  useGetApiAttendancePeriods,
} from "@/api/endpoints/period/period";
import {
  useGetApiAttendanceOvertimeMachine,
  useGetApiAttendanceOvertimeMachinePersonsUnassigned,
} from "@/api/endpoints/overtime-machine/overtime-machine";
import { useGetApiAttendancePeriodsCodeFrontlineWorkbenchCounts } from "@/api/endpoints/frontline-workbench/frontline-workbench";
import { useGetApiAttendancePeriodsCodeScheduleAnomaliesSummary } from "@/api/endpoints/schedule-anomaly/schedule-anomaly";
import { useGetApiAttendancePeriodsCodeWecomNoRecordsSummary } from "@/api/endpoints/we-com-no-record/we-com-no-record";
import type {
  JcStackAttendanceImportImportCoverageDto as ImportCoverageDto,
  JcStackAttendanceSettlementFrontlineCompareItems,
  JcStackAttendanceSettlementSummarizeResultDto,
  JcStackAttendanceSettlementWeComNoRecordSummaryDto as NoRecordSummaryDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { type Status, StatusBadge } from "@/components/abp/table/status-badge";
import { tenantTimeZone, useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant, toDateInput, todayIso } from "@/components/attendance/time";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { cn } from "@/lib/utils";
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { AttendancePermissions } from "@/permissions";
import { useNextYearCalendarNotice } from "@/routes/_layout/_authed/holiday-calendars/-next-year-notice";
import { IMPORT_KIND_KEYS } from "@/routes/_layout/_authed/imports/-imports";
import {
  CloseDialog,
  ReopenDialog,
  SummarizeDialog,
} from "@/routes/_layout/_authed/periods/$code/-action-dialogs";
import { DataExportDialog } from "@/routes/_layout/_authed/periods/$code/-data-export-dialog";
import { IssuesExportDialog } from "@/routes/_layout/_authed/periods/$code/-issues-export-dialog";
import { dataExportRows } from "@/routes/_layout/_authed/periods/$code/-data-export";
import { ExportSummariesDialog } from "@/routes/_layout/_authed/periods/$code/-export-dialog";
import { usePendingRequests } from "@/routes/_layout/_authed/periods/$code/-pending-requests";
import { useLeaveComparisonPending } from "@/routes/_layout/_authed/periods/$code/-leave-comparison-tab";
import {
  RecalculateDialog,
  RecalculationProgress,
} from "@/routes/_layout/_authed/periods/$code/-recalculate";
import { BulkImportDialog } from "@/routes/_layout/_authed/imports/-bulk-import-dialog";
import { BulkExcuseDialog, useCanBulkExcuse } from "@/routes/_layout/_authed/periods/$code/-bulk-excuse-dialog";
import { BulkMakeupDialog, useCanBulkMakeup } from "@/routes/_layout/_authed/periods/$code/-bulk-makeup-dialog";
import { IssueTrendView } from "@/routes/_layout/_authed/periods/$code/-issue-trend-view";
import { invalidateNoRecords, worklistNoRecordVisible } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";
import { WeComPeriodSync } from "@/routes/_layout/_authed/periods/$code/-wecom-period-sync";
import {
  EmployeeIssueTable,
  useUnreviewedEmployeeCount,
} from "@/routes/_layout/_authed/periods/$code/-employee-issue-table";
import { displayUser } from "@/routes/_layout/_authed/periods/-display-user";
import { readCompareItems } from "@/routes/_layout/_authed/reconcile/-frontline";
import {
  PERIOD_STATUS_KEYS,
  PERIOD_STATUS_TONE,
  sortPeriodsByDateFromDesc,
} from "@/routes/_layout/_authed/periods/-periods";
import { usePeriodInspection } from "@/routes/_layout/_authed/periods/-period-inspection";
import {
  affectingSetupIssues,
  type CoverageState,
  coverageState,
  ISSUE_TYPES,
  RUN_STATUS_KEYS,
  shouldKeepPolling,
  visibleCoverageRows,
  type WorkbenchAction,
  workbenchActions,
} from "@/routes/_layout/_authed/periods/-workbench";

/** 菜单里的分组名：小号灰字，和可点的菜单项区分开。 */
const MENU_GROUP_LABEL = "text-xs font-normal text-muted-foreground";

/** 「今天」在 loader 里算：渲染期调 `new Date()` 会让服务端与客户端算出不同的今天
 *  （东八区凌晨尤其明显），封账按钮的显隐就会在水合时翻转。 */
const searchSchema = z.object({
  view: z.enum(["todo", "trend"]).optional().catch(undefined),
});

export const Route = createFileRoute("/_layout/_authed/periods/$code/")({
  validateSearch: searchSchema,
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  loader: ({ context }) => ({ today: todayIso(tenantTimeZone(context.appState.config)) }),
  component: PeriodWorkbenchPage,
});

/** 只在非常态出现的告警：正文后面直接跟处置动作，看完就能动手。 */
function WorkbenchAlert(props: {
  title: string;
  children: ReactNode;
  action: ReactNode;
  variant?: "default" | "destructive";
}) {
  return (
    <Alert variant={props.variant}>
      <TriangleAlert width={16} height={16} />
      <AlertTitle>{props.title}</AlertTitle>
      <AlertDescription className="flex flex-wrap items-center gap-3">
        <span>{props.children}</span>
        {props.action}
      </AlertDescription>
    </Alert>
  );
}

const FOOT_LINK = "rounded-sm text-foreground underline-offset-4 hover:underline focus-visible:ring-2 focus-visible:ring-ring";

/** 卡面的数：大号数字跟一个小号单位，单位不和数字抢视线。 */
function TileNumber(props: { value: ReactNode; unit: string }) {
  return (
    <>
      {props.value}
      <span className="ml-1 text-sm text-muted-foreground">{props.unit}</span>
    </>
  );
}

/** 标题前的记号只回答「要不要我动手」：有数亮提醒点，清零打勾，等别人的画钟。数还没出来时不画，免得先闪一个勾。 */
function TileMark(props: { count: number | undefined; waiting?: boolean }) {
  if (props.waiting) return <Clock width={14} height={14} aria-hidden />;
  if (props.count === undefined) return null;
  return props.count > 0 ? (
    <span aria-hidden className="size-2 shrink-0 rounded-full bg-status-warning" />
  ) : (
    <Check width={14} height={14} aria-hidden className="shrink-0 text-status-success" />
  );
}

/** 入口卡里的一格：标题、一个数、一行短提示，完整说明放悬停提示。数不出来时不显示数字，也不挡住入口。
 *  清零后短提示没有意义，收起但占住那一行，免得同排各格高低不齐。
 *
 *  `waiting` 是「在等别人」：数再大也不用 HR 动手，不亮提醒点，数字退成灰色。 */
function TileCell(props: {
  title: string;
  count: number | undefined;
  value?: ReactNode;
  unit: string;
  hint?: string;
  tooltip?: string;
  waiting?: boolean;
  /** 没有权限点进去的人只看数，外面不套链接。 */
  link?: LinkProps;
}) {
  const body = (
    <>
      <p className="flex items-center gap-2 text-sm whitespace-nowrap text-muted-foreground">
        <TileMark count={props.count} waiting={props.waiting} />
        {props.title}
      </p>
      <p className={cn("mt-1 min-h-8 text-2xl tabular-nums", props.waiting && "text-muted-foreground")}>
        {props.count === undefined ? null : <TileNumber value={props.value ?? props.count} unit={props.unit} />}
      </p>
      <p className="min-h-4 truncate text-xs text-muted-foreground">{props.count === 0 ? null : props.hint}</p>
    </>
  );
  // 每格左侧都画分隔线，容器左移 1px 裁掉每一行行首那条，换行后也不会露出来
  const cell =
    "relative block min-w-0 border-l border-transparent px-4 py-2 before:absolute before:inset-y-2 before:-left-px before:border-l before:border-border";
  return props.link ? (
    <Link
      {...props.link}
      title={props.tooltip}
      className={cn(cell, "hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none focus-visible:ring-inset")}
    >
      {body}
    </Link>
  ) : (
    <div className={cell} title={props.tooltip}>
      {body}
    </div>
  );
}

/** 入口卡：一组格子，底下可带一行次要入口。`className` 给出这组的最小宽度与增长份额——
 *  放不下时整组换行，少了哪一组，剩下的自动铺满。 */
function TileGroup(props: { title: string; className: string; children: ReactNode; foot?: ReactNode }) {
  return (
    <Card className={cn("min-w-0 gap-0 overflow-hidden pt-3 pb-0", props.className)}>
      <h2 className="px-4 text-sm font-medium">{props.title}</h2>
      <div className="-ml-px grid grid-cols-[repeat(auto-fit,minmax(min(8.5rem,100%),1fr))] pt-1 pb-2">{props.children}</div>
      {props.foot ? (
        <div className="mt-auto flex flex-wrap gap-x-4 gap-y-1 border-t border-border px-4 py-2 text-xs text-muted-foreground tabular-nums">
          {props.foot}
        </div>
      ) : null}
    </Card>
  );
}

/** 【核对】组：一线待核人数与假勤待确认张数；底行只报会影响核算的配置异常，没有就不出现，全部明细从【报表】菜单进。
 *
 *  工作台 DTO 的 `setupIssues` 字典以枚举成员名为键（不是列表页那样的数字），
 *  词条键沿用配置异常页那一套 `App::SetupIssueType:*`，两处不维护第二份码表。 */
function CheckGroup(props: { code: string; setupCounts: Record<string, number | undefined>; probeFailed: boolean }) {
  const L = useLocalization();
  const params = { code: props.code };
  // 对比项与工作台综合标签同一组（存在浏览器里）
  const [compareItems] = useState(() => readCompareItems());
  const counts = useGetApiAttendancePeriodsCodeFrontlineWorkbenchCounts(props.code, {
    compareItems: compareItems as JcStackAttendanceSettlementFrontlineCompareItems,
  }).data;
  const leave = useLeaveComparisonPending(props.code);
  const affecting = affectingSetupIssues(props.setupCounts);
  const breakdown = affecting.types.map(({ type, count }) => `${L(`App::SetupIssueType:${type}`)} ${count}`).join("\n");
  return (
    <TileGroup
      title={L("App::WorkbenchGroup:Check")}
      className="shrink grow-[2] basis-full @4xl:basis-68"
      foot={
        affecting.total > 0 || props.probeFailed ? (
          <>
            <span>{L("App::WorkbenchSetupIssues")}</span>
            {affecting.total > 0 ? (
              <Link
                to="/periods/$code/setup-issues"
                params={params}
                title={breakdown}
                className={cn(FOOT_LINK, "inline-flex items-center gap-2")}
              >
                <TileMark count={affecting.total} />
                {L("App::WorkbenchSetupAffecting", affecting.total)}
              </Link>
            ) : null}
            {props.probeFailed ? (
              <Link to="/periods/$code/setup-issues" params={params} className={FOOT_LINK}>
                <StatusBadge status="warning">{L("App::WorkbenchInspectionProbeFailed")}</StatusBadge>
              </Link>
            ) : null}
          </>
        ) : null
      }
    >
      <TileCell
        title={L("App::WorkbenchTile:Frontline")}
        count={counts === undefined ? undefined : (counts.pendingPeople ?? 0)}
        unit={L("App::WorkbenchUnit:People")}
        hint={
          counts === undefined
            ? undefined
            : L("App::FrontlineWorkbench:CardShort", counts.overtimePendingPeople ?? 0, counts.clerkDifferPeople ?? 0)
        }
        tooltip={
          counts === undefined
            ? undefined
            : L(
                "App::FrontlineWorkbench:CardDetail",
                counts.overtimePendingPeople ?? 0,
                counts.clerkDifferPeople ?? 0,
                counts.clerkFileCount ?? 0,
              )
        }
        link={{ to: "/periods/$code/frontline", params }}
      />
      <TileCell
        title={L("App::WorkbenchTile:Leave")}
        count={leave}
        unit={L("App::WorkbenchUnit:Sheets")}
        hint={L("App::LeaveComparison:CardShort")}
        tooltip={L("App::LeaveComparison:CardHint")}
        link={{ to: "/periods/$code/leave-review", params }}
      />
    </TileGroup>
  );
}

/** 【异常】组：核算异常、排班异常与企微无记录的人数，各自点进各自的专页。几处都有的人各算一次，不写合计。
 *  看不到打卡的人没有排班那一格，没有企微无记录的人时没有第三格；数不出来时不显示数字、不挡入口。
 *  加班打卡独立统计、不挡封账，只在底行写一句，没有异常也没有待对应的人时不出现。 */
function AnomaliesGroup(props: {
  code: string;
  dateFrom: string;
  dateTo: string;
  issueEmployees: number | undefined;
  noRecord: NoRecordSummaryDto | undefined;
}) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const seesSchedule = can(AttendancePermissions.Punches.Default);
  const opensIssues = can(AttendancePermissions.Calculation.Default);
  // 弹性时长页与列表接口要 FlexibleHours；没授的人这一行整个不出现
  const seesMachine = can(AttendancePermissions.FlexibleHours.Default);
  const params = { code: props.code };
  // 与排班异常专页同一个查询，点进去时直接用缓存
  const schedule = useGetApiAttendancePeriodsCodeScheduleAnomaliesSummary(props.code, {
    query: { enabled: seesSchedule },
  }).data;
  // 只要合计，行取最少
  const machine = useGetApiAttendanceOvertimeMachine(
    { From: props.dateFrom, To: props.dateTo, HasIssue: true, MaxResultCount: 1 },
    { query: { enabled: seesMachine && props.dateFrom !== "" && props.dateTo !== "" } },
  ).data?.totals;
  const machinePeople = machine?.people ?? 0;
  // 待对应不分周期，与加班打卡页一致
  const machineUnassigned =
    useGetApiAttendanceOvertimeMachinePersonsUnassigned({ query: { enabled: seesMachine } }).data?.items?.length ?? 0;
  const seesNoRecord = worklistNoRecordVisible(props.noRecord?.people);
  const cells = 1 + (seesSchedule ? 1 : 0) + (seesNoRecord ? 1 : 0);
  return (
    <TileGroup
      title={L("App::WorkbenchAnomaly:Title")}
      className={cn("shrink", cells === 3 ? "grow-[3] basis-[28rem]" : "grow-[2] basis-72")}
      foot={
        seesMachine && (machinePeople > 0 || machineUnassigned > 0) ? (
          <>
            <span>{L("App::OvertimeMachine:Title")}</span>
            {machinePeople > 0 ? (
              <Link
                to="/flexible-hours"
                search={{ tab: "issues", from: props.dateFrom, to: props.dateTo, period: props.code }}
                className={FOOT_LINK}
              >
                {L("App::WorkbenchAnomaly:MachineIssues", machinePeople, machine?.issueDays ?? 0)}
              </Link>
            ) : null}
            {machineUnassigned > 0 ? (
              <Link
                to="/flexible-hours"
                search={{ tab: "persons", from: props.dateFrom, to: props.dateTo, period: props.code }}
                className={FOOT_LINK}
                title={L("App::WorkbenchAnomaly:MachineUnassignedHint")}
              >
                {L("App::WorkbenchAnomaly:MachineUnassigned", machineUnassigned)}
              </Link>
            ) : null}
          </>
        ) : null
      }
    >
      <TileCell
        title={L("App::WorkbenchAnomaly:Calculation")}
        count={props.issueEmployees}
        unit={L("App::WorkbenchUnit:People")}
        hint={L("App::WorkbenchAnomaly:CalculationShort")}
        link={opensIssues ? { to: "/periods/$code/issues", params } : undefined}
      />
      {seesSchedule ? (
        <TileCell
          title={L("App::WorkbenchAnomaly:Schedule")}
          count={schedule === undefined ? undefined : (schedule.people ?? 0)}
          unit={L("App::WorkbenchUnit:People")}
          hint={L("App::WorkbenchAnomaly:ScheduleShort")}
          tooltip={
            schedule
              ? L("App::WorkbenchAnomaly:ScheduleSplit", schedule.offSchedulePeople ?? 0, schedule.shiftMismatchPeople ?? 0)
              : undefined
          }
          link={{ to: "/periods/$code/schedule-anomalies", params }}
        />
      ) : null}
      {seesNoRecord ? (
        <TileCell
          title={L("App::WeComNoRecord:Mark")}
          count={props.noRecord?.people ?? 0}
          unit={L("App::WorkbenchUnit:People")}
          hint={L("App::WeComNoRecord:CardDays", props.noRecord?.days ?? 0)}
          link={{ to: "/periods/$code/wecom-no-record", params }}
        />
      ) : null}
    </TileGroup>
  );
}

/** 【等待】组：企微还在审批中的假勤，数的是整个周期内审批中的四类单涉及几个人，明细在专页按类型分 tab。 */
function WaitingGroup(props: { code: string; dateFrom: string; dateTo: string }) {
  const L = useLocalization();
  // 与专页的 tab 角标同一组查询，点进去时直接用缓存
  const pending = usePendingRequests(props.dateFrom, props.dateTo);
  return (
    <TileGroup title={L("App::WorkbenchGroup:Waiting")} className="shrink grow basis-36">
      <TileCell
        waiting
        title={L("App::PendingRequests:CardTitle")}
        count={pending.ready ? pending.employees.count : undefined}
        value={pending.ready && !pending.employees.complete ? `≥${pending.employees.count}` : undefined}
        unit={L("App::WorkbenchUnit:People")}
        hint={L("App::PendingRequests:CardShort")}
        tooltip={L("App::PendingRequests:CardHint")}
        link={{ to: "/periods/$code/pending-requests", params: { code: props.code } }}
      />
    </TileGroup>
  );
}

const COVERAGE_TONE: Record<CoverageState, Status> = {
  missing: "neutral",
  synced: "neutral",
  imported: "success",
  complete: "success",
  gap: "warning",
};

/** 一个种类一枚徽标，只有不齐的才把话说全：齐了的只留种类名，区间等于整个周期，再写一遍没有信息量。
 *  就地更新的快照没有覆盖区间，要看的是多久没同步，所以带最近同步时间。 */
function CoverageChip(props: { item: ImportCoverageDto; dateFrom: string; dateTo: string }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { item } = props;
  const state = coverageState(item, props.dateFrom, props.dateTo);
  const kindKey = item.kind === undefined ? undefined : IMPORT_KIND_KEYS[item.kind];
  const kind = kindKey ? L(kindKey) : item.kind;
  return (
    <StatusBadge status={COVERAGE_TONE[state]}>
      <span className="tabular-nums">
        {kind}
        {state === "missing" ? ` ${L("App::WorkbenchCoverageMissing")}` : null}
        {state === "synced"
          ? ` ${L("App::WorkbenchCoverageSyncedAt", formatInstant(item.lastBatchAtUtc, timeZone))}`
          : null}
        {state === "gap"
          ? ` ${L(
              "App::WorkbenchCoverageOnly",
              toDateInput(item.coveredFrom).slice(5),
              toDateInput(item.coveredThrough).slice(5),
            )}`
          : null}
      </span>
    </StatusBadge>
  );
}

/** 开工前置条件是「这个月的数据齐了吗」，所以每个种类各占一项，
 *  而不是只报最后一次任意种类的导入——那回答不了这个问题。
 *
 *  「账号未关联被跳过」各种类的成因和去处都一样，合成一句报总数，不在每个种类下面各写一遍。 */
function ImportCoverageCard(props: {
  coverage: ImportCoverageDto[];
  dateFrom: string;
  dateTo: string;
}) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const can = usePermissionChecker();
  const canOpenBatch = can(AttendancePermissions.Imports.Default);
  const rows = visibleCoverageRows(props.coverage);
  const ready = rows.filter((item) => {
    const state = coverageState(item, props.dateFrom, props.dateTo);
    return state !== "missing" && state !== "gap";
  }).length;
  const skipped = rows.filter((item) => (item.skippedNotInRoster ?? 0) > 0);
  const skippedTotal = skipped.reduce((sum, item) => sum + (item.skippedNotInRoster ?? 0), 0);
  return (
    <Card className="!mb-5 gap-2 py-3.5">
      <CardContent className="space-y-2.5 px-4">
        <ul className="flex flex-wrap items-center gap-2 text-sm">
          <li className="mr-1 text-muted-foreground">
            {L("App::WorkbenchImportCoverage")}{" "}
            <span className="text-foreground tabular-nums">
              {ready} / {rows.length}
            </span>
          </li>
          {rows.map((item) => {
            const chip = (
              <CoverageChip item={item} dateFrom={props.dateFrom} dateTo={props.dateTo} />
            );
            return (
              <li key={item.kind}>
                {canOpenBatch && item.lastBatchId ? (
                  <Link
                    to="/imports/$id"
                    params={{ id: item.lastBatchId }}
                    title={formatInstant(item.lastBatchAtUtc, timeZone)}
                    className="rounded-full focus-visible:ring-2 focus-visible:ring-ring"
                  >
                    {chip}
                  </Link>
                ) : (
                  chip
                )}
              </li>
            );
          })}
        </ul>
        {skippedTotal > 0 ? (
          <p className="flex flex-wrap items-center gap-x-3 gap-y-1 border-t border-border pt-2.5 text-sm">
            <span>{L("App::CoverageSkippedTotal", skippedTotal)}</span>
            <span className="text-muted-foreground tabular-nums">
              {skipped
                .map((item) => {
                  const key = item.kind === undefined ? undefined : IMPORT_KIND_KEYS[item.kind];
                  return `${key ? L(key) : item.kind} ${item.skippedNotInRoster}`;
                })
                .join(" · ")}
            </span>
            <PermissionGuard policy={AttendancePermissions.Employees.Default}>
              <Link to="/wecom-accounts" className="ml-auto underline-offset-4 hover:underline">
                {L("App::GoToWecomAccounts")}
              </Link>
            </PermissionGuard>
          </p>
        ) : null}
      </CardContent>
    </Card>
  );
}

/** 「看结果」的入口收在一个菜单里：月报、汇总、三种导出都是核算之后的事，并排摆六个等重的按钮分不出主次。
 *  月报要先选范围，所以走对话框；异常两类从这里导出的是本期全部，要按筛选导出核算异常去核算异常页。 */
function ReportsMenu(props: {
  code: string;
  dateFrom: string;
  dateTo: string;
  onSummarize?: () => void;
  onImport?: () => void;
  onBulkMakeup?: () => void;
  onBulkExcuse?: () => void;
}) {
  const L = useLocalization();
  const { code } = props;
  const can = usePermissionChecker();
  const [summariesOpen, setSummariesOpen] = useState(false);
  const [issuesExportOpen, setIssuesExportOpen] = useState(false);
  const [dataExportOpen, setDataExportOpen] = useState(false);
  const hasExportRows = dataExportRows(can, { code, dateFrom: props.dateFrom, dateTo: props.dateTo }).length > 0;
  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="outline">
            {L("App::WorkbenchReports")}
            <ChevronDown width={14} height={14} />
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end">
          <DropdownMenuLabel className={MENU_GROUP_LABEL}>{L("App::WorkbenchReports:View")}</DropdownMenuLabel>
          <DropdownMenuItem asChild>
            <Link to="/periods/$code/summaries" params={{ code }}>
              {L("App::Summaries")}
            </Link>
          </DropdownMenuItem>
          {can(AttendancePermissions.FlexibleHours.Default) ? (
            <DropdownMenuItem asChild>
              <Link
                to="/flexible-hours"
                search={{ from: props.dateFrom || undefined, to: props.dateTo || undefined, period: code }}
              >
                {L("App::OvertimeMachine:Title")}
              </Link>
            </DropdownMenuItem>
          ) : null}
          <DropdownMenuItem asChild>
            <Link to="/periods/$code/setup-issues" params={{ code }}>
              {L("App::SetupIssues")}
            </Link>
          </DropdownMenuItem>
          {props.onSummarize || props.onImport || props.onBulkMakeup || props.onBulkExcuse ? (
            <>
              <DropdownMenuSeparator />
              <DropdownMenuLabel className={MENU_GROUP_LABEL}>{L("App::WorkbenchReports:Process")}</DropdownMenuLabel>
            </>
          ) : null}
          {props.onSummarize ? (
            <DropdownMenuItem onSelect={props.onSummarize}>
              {L("App::WorkbenchSummarize")}
            </DropdownMenuItem>
          ) : null}
          {props.onImport ? (
            <DropdownMenuItem onSelect={props.onImport}>
              {L("App::WorkbenchImportWeCom")}
            </DropdownMenuItem>
          ) : null}
          {props.onBulkMakeup ? (
            <DropdownMenuItem onSelect={props.onBulkMakeup}>
              {L("App::BulkMakeup:Title")}
            </DropdownMenuItem>
          ) : null}
          {props.onBulkExcuse ? (
            <DropdownMenuItem onSelect={props.onBulkExcuse}>
              {L("App::BulkExcuse:Title")}
            </DropdownMenuItem>
          ) : null}
          {hasExportRows ? (
            <>
              <DropdownMenuSeparator />
              <DropdownMenuItem onSelect={() => setDataExportOpen(true)}>
                <Download width={14} height={14} />
                {L("App::DataExport:Title")}
              </DropdownMenuItem>
            </>
          ) : null}
        </DropdownMenuContent>
      </DropdownMenu>
      {dataExportOpen ? (
        <DataExportDialog
          code={code}
          dateFrom={props.dateFrom}
          dateTo={props.dateTo}
          onClose={() => setDataExportOpen(false)}
          onOptions={(options) => {
            setDataExportOpen(false);
            if (options === "period") setSummariesOpen(true);
            else setIssuesExportOpen(true);
          }}
        />
      ) : null}
      {/* 只在打开时挂载：常驻会让每次进工作台都去拉部门与考勤组，关掉也留着上次选的范围。 */}
      {summariesOpen ? (
        <ExportSummariesDialog code={code} open onOpenChange={setSummariesOpen} />
      ) : null}
      {issuesExportOpen ? <IssuesExportDialog code={code} onClose={() => setIssuesExportOpen(false)} /> : null}
    </>
  );
}

/** 周期切换器：登录落点只会送到一个周期，看别的月份不该绕回周期列表再点进来。
 *  列表拉不到时退回只显示周期号，不让切换器挡住工作台本身。 */
function PeriodSwitcher(props: { code: string }) {
  const L = useLocalization();
  const navigate = useNavigate();
  const query = useGetApiAttendancePeriods({});
  const items = useMemo(() => sortPeriodsByDateFromDesc(query.data?.items ?? []), [query.data]);
  if (!items.some((item) => item.code === props.code)) {
    return <span className="tabular-nums">{props.code}</span>;
  }
  return (
    <Select
      value={props.code}
      onValueChange={(next) => navigate({ to: "/periods/$code", params: { code: next } })}
    >
      <SelectTrigger size="sm" aria-label={L("App::PeriodCode")} className="tabular-nums">
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {items.map((item) => (
          <SelectItem key={item.code} value={item.code ?? ""} className="tabular-nums">
            {item.code}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}

/** 切换周期只换路由参数、组件不卸载；按周期号重挂，免得上一期的重算进度、巡检等待与打开的对话框串到下一期。 */
function PeriodWorkbenchPage() {
  const { code } = Route.useParams();
  return <PeriodWorkbench key={code} code={code} />;
}

function PeriodWorkbench({ code }: { code: string }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { today } = Route.useLoaderData();
  const can = usePermissionChecker();
  const viewSearch = Route.useSearch().view;
  const seesAnalysis = can(AttendancePermissions.Calculation.Default);
  const view = seesAnalysis ? (viewSearch ?? "todo") : "todo";
  const navigateView = useNavigate({ from: Route.fullPath });
  const setView = (next: string) =>
    void navigateView({ search: { view: next === "trend" ? "trend" : undefined }, replace: true });
  const nextYearNotice = useNextYearCalendarNotice();
  const queryClient = useQueryClient();
  const [openAction, setOpenAction] = useState<WorkbenchAction | null>(null);
  const [startedRunId, setStartedRunId] = useState<string | null>(null);
  const [bulkMakeupOpen, setBulkMakeupOpen] = useState(false);
  const [bulkExcuseOpen, setBulkExcuseOpen] = useState(false);
  const canBulkExcuse = useCanBulkExcuse();
  const canBulkMakeup = useCanBulkMakeup();
  const { query, beginWait } = usePeriodInspection(code);
  const period = query.data;
  // 后端给的是月首日；界面只说到月
  const rosterMissing =
    (period?.rosterMissingMonths ?? []).map((month) => month.slice(0, 7)).join("、") || null;
  const unreviewedEmployees = useUnreviewedEmployeeCount(code);
  const seesSchedule = usePermissionChecker()(AttendancePermissions.Punches.Default);
  const scheduleSummary = useGetApiAttendancePeriodsCodeScheduleAnomaliesSummary(code, {
    query: { enabled: seesSchedule },
  }).data;
  const noRecord = useGetApiAttendancePeriodsCodeWecomNoRecordsSummary(code, {
    query: { enabled: seesAnalysis },
  }).data;

  const status = (period?.status ?? 0) as 0 | 1 | 2;
  const dateTo = period?.dateTo ?? "";
  const hasEnded = dateTo !== "" && dateTo < today;
  const actions = period
    ? workbenchActions(status, hasEnded, {
        summarize: can(AttendancePermissions.Periods.Summarize),
        close: can(AttendancePermissions.Periods.Close),
        reopen: can(AttendancePermissions.Periods.Reopen),
        recalculate: can(AttendancePermissions.Calculation.Recalculate),
        import: can(AttendancePermissions.Imports.Create),
      })
    : [];

  // 列表页的 key 与工作台的 key 没有共同前缀，只刷工作台会让列表在 staleTime 内继续显示旧状态；
  // 不带参数的列表 key 是所有分页变体的前缀，不会误伤 /{code}
  const refresh = useCallback(async () => {
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeQueryKey(code) }),
      queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsQueryKey() }),
    ]);
  }, [queryClient, code]);

  // 封账与重开会让企微无记录整期清空或重新出现，重算会改变哪些天还算
  const refreshAll = useCallback(async () => {
    await Promise.all([refresh(), invalidateNoRecords(queryClient, code)]);
  }, [refresh, queryClient, code]);

  // 重算结束后端会重新巡检，快照仍要等作业写完；等待段开在 run 落到终态时而不是发起重算时——
  // 一次重算可能跑得比等待窗口还久，早开会在巡检出结果前就到点。
  const onRunSettled = useCallback(async () => {
    beginWait();
    await refreshAll();
  }, [beginWait, refreshAll]);

  const onSummarized = async (result: JcStackAttendanceSettlementSummarizeResultDto) => {
    await refresh();
    toast.success(L("App::WorkbenchSummarizeDone", result.employees ?? 0, result.changed ?? 0));
  };
  const onClosed = async (result: JcStackAttendanceSettlementSummarizeResultDto) => {
    await refreshAll();
    toast.success(L("App::WorkbenchCloseDone", result.employees ?? 0, result.changed ?? 0));
  };
  // 刷新页面后仍要看得见进行中的重算：本次会话没起过 run 时，认领周期 DTO 记的上一次 run。
  // 只认领一次并存进 state——派生值会在 run 落到终态、工作台跟着刷新时变回 null，
  // 卡片就在结果出来那一刻消失，而失败明细恰恰是那时候才要看。
  useEffect(() => {
    if (!startedRunId && period?.lastRunId && shouldKeepPolling(period.lastRunStatus ?? undefined)) {
      setStartedRunId(period.lastRunId);
    }
  }, [startedRunId, period?.lastRunId, period?.lastRunStatus]);

  const onStarted = async (id: string) => {
    setStartedRunId(id);
    await refresh();
    toast.success(L("App::WorkbenchRecalculateStarted"));
  };
  const onReopened = async () => {
    await refreshAll();
    toast.success(L("App::WorkbenchReopenDone"));
  };

  // 进度卡认领过一次就不换，同步之后新起的重算要看周期上的最近一次
  const recalculationRunId =
    period?.lastRunId && shouldKeepPolling(period.lastRunStatus ?? undefined) ? period.lastRunId : startedRunId;

  const statusKey = PERIOD_STATUS_KEYS[status];
  const runStatusKey =
    period?.lastRunStatus == null ? undefined : RUN_STATUS_KEYS[period.lastRunStatus];
  const lastRunFailed = period?.lastRunFailed ?? 0;
  // 周期还没结束时「未核算」里装的多半是还没到的那些天，报出来只会教人无视这条告警。
  const uncalculatedDays = hasEnded ? (period?.uncalculatedDays ?? 0) : 0;

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="space-y-1">
          <h1 className="text-2xl font-normal">{L("App::PeriodWorkbench")}</h1>
          <p className="flex items-center gap-2 text-sm text-muted-foreground">
            <PeriodSwitcher code={code} />
            {period ? (
              <>
                {/* 分隔点：两串都是数字，只靠间距会被读成一个长日期 */}
                <span aria-hidden>·</span>
                <span className="tabular-nums">
                  {period.dateFrom} – {period.dateTo}
                </span>
              </>
            ) : null}
            {period ? (
              <StatusBadge status={PERIOD_STATUS_TONE[status] ?? "neutral"}>
                {statusKey ? L(statusKey) : status}
              </StatusBadge>
            ) : null}
          </p>
          {status === 2 && period?.reopenReason ? (
            <p className="text-sm text-muted-foreground">
              {L("App::WorkbenchReopenReason")}: {period.reopenReason}
              {period.reopenedBy ? (
                <span className="ml-2">
                  {L("App::WorkbenchReopenedBy")}: {displayUser(period.reopenedByName, period.reopenedBy)}
                </span>
              ) : null}
            </p>
          ) : null}
          {status === 1 && period?.closedBy ? (
            <p className="text-sm text-muted-foreground">
              {L("App::WorkbenchClosedBy")}: {displayUser(period.closedByName, period.closedBy)}
              <span className="ml-2 tabular-nums">
                {formatInstant(period.closedAtUtc, timeZone)}
              </span>
            </p>
          ) : null}
          {/* 上次重算连同「配置已变 / 已导入」两枚徽标放在这里：它们说的是本周期当前处于什么
              状态，和上面的重开原因、封账人是同一类信息；而且它们警告的正是右边那个重算按钮
              该不该按，挨着它才读得到。此前这段是卡片组下面的一行游离文字，没有容器也没有归属。 */}
          {period ? (
          <p className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm text-muted-foreground">
            <span>{L("App::WorkbenchLastRun")}</span>
            {period.lastRunId ? (
              <span>
                {runStatusKey ? L(runStatusKey) : null}
                {/* 这个数是所有人的日行合计，不是「多少天」——写成「14818 天」会被读成一个月有
                    一万多天。千分位也加上，五位数裸着摆很难一眼读出量级。
                    locale 写死：不写会取运行时 locale，服务端与浏览器不一致时分隔符不同，水合会对不上。
                    中英两份文案都用逗号分隔，一种格式够了。 */}
                <span className="ml-2 tabular-nums">
                  {L(
                    "App::WorkbenchLastRunDays",
                    (period.lastRunTotalDays ?? 0).toLocaleString("en-US"),
                  )}
                </span>
              </span>
            ) : (
              <span>—</span>
            )}
            {/* 徽标只说「变了」，具体时刻放悬停提示：一行小字里塞两个时间戳，HR 会把它读成重算时间。
                后端取的是全系统最后一次配置改动，不分周期，所以文案不能说成本期配置变了。 */}
            {period.configChangedSinceLastRun ? (
              <Tooltip>
                <TooltipTrigger asChild>
                  <span>
                    <StatusBadge status="warning">{L("App::WorkbenchConfigChanged")}</StatusBadge>
                  </span>
                </TooltipTrigger>
                <TooltipContent>
                  {L(
                    "App::WorkbenchConfigChangedAt",
                    formatInstant(period.configChangedAtUtc, timeZone),
                  )}
                </TooltipContent>
              </Tooltip>
            ) : null}
            {period.importedSinceLastRun ? (
              <StatusBadge status="warning">{L("App::WorkbenchImportedSinceLastRun")}</StatusBadge>
            ) : null}
            {rosterMissing ? (
              <Tooltip>
                <TooltipTrigger asChild>
                  <span>
                    <StatusBadge status="warning">
                      {L("App::WorkbenchRosterMissing", rosterMissing)}
                    </StatusBadge>
                  </span>
                </TooltipTrigger>
                <TooltipContent className="max-w-80">{L("App::WorkbenchRosterMissingHint")}</TooltipContent>
              </Tooltip>
            ) : null}
          </p>
          ) : null}
        </div>
        {/* workbenchActions 已按状态与权限过滤，PermissionGuard 是第二道保险：权限变化后按钮直接消失而不是灰显。
         *  主按钮是重算——HR 每月真正要按的那个；汇总在重算后自动发生，退成次级。 */}
        <div className="flex flex-wrap items-center gap-2">
          <ReportsMenu
            code={code}
            dateFrom={toDateInput(period?.dateFrom)}
            dateTo={toDateInput(period?.dateTo)}
            onSummarize={actions.includes("summarize") ? () => setOpenAction("summarize") : undefined}
            onImport={actions.includes("import") ? () => setOpenAction("import") : undefined}
            // 封账后后端既不列缺卡的日子也不收补卡，入口跟着消失
            onBulkMakeup={period && status !== 1 && canBulkMakeup ? () => setBulkMakeupOpen(true) : undefined}
            onBulkExcuse={period && status !== 1 && canBulkExcuse ? () => setBulkExcuseOpen(true) : undefined}
          />
          <WeComPeriodSync code={code} recalculationRunId={recalculationRunId} onRecalculationSettled={onRunSettled} />
          {actions.includes("recalculate") ? (
            <PermissionGuard policy={AttendancePermissions.Calculation.Recalculate}>
              <Button onClick={() => setOpenAction("recalculate")}>
                {L("App::WorkbenchRecalculate")}
              </Button>
            </PermissionGuard>
          ) : null}
          {/* 封账是本页唯一不可逆的动作：和日常按钮之间隔一道竖线，样式换成危险色描边。
           *  实心红留给「点下去立刻就没了」那一类，这里后面还有一层确认框。 */}
          {actions.includes("close") ? (
            <PermissionGuard policy={AttendancePermissions.Periods.Close}>
              <span className="ml-2 border-l border-border pl-4">
                <Button
                  variant="outline"
                  className="border-destructive/40 text-destructive hover:bg-destructive/10 hover:text-destructive"
                  onClick={() => setOpenAction("close")}
                >
                  {L("App::WorkbenchClose")}
                </Button>
              </span>
            </PermissionGuard>
          ) : null}
          {actions.includes("reopen") ? (
            <PermissionGuard policy={AttendancePermissions.Periods.Reopen}>
              <span className="ml-2 border-l border-border pl-4">
                <Button variant="outline" onClick={() => setOpenAction("reopen")}>
                  {L("App::WorkbenchReopen")}
                </Button>
              </span>
            </PermissionGuard>
          ) : null}
        </div>
      </div>

      {/* 不跟着周期加载走：它说的是下一年，与本周期取没取到无关。 */}
      {nextYearNotice ? (
        <WorkbenchAlert
          title={nextYearNotice.title}
          variant={nextYearNotice.variant}
          action={
            <PermissionGuard policy={AttendancePermissions.HolidayCalendars.Default}>
              <Button asChild variant="outline" size="sm">
                <Link to="/holiday-calendars">{L("App::HolidayCalendars")}</Link>
              </Button>
            </PermissionGuard>
          }
        >
          {nextYearNotice.message}
        </WorkbenchAlert>
      ) : null}

      {/* 待办是封账前要逐项清掉的事；异常分析回答「数字可不可信、谁反复、有没有人没登记」，两者都看同一个周期。 */}
      {seesAnalysis ? (
        <Tabs value={view} onValueChange={setView}>
          <TabsList>
            <TabsTrigger value="todo">{L("App::WorkbenchTabTodo")}</TabsTrigger>
            <TabsTrigger value="trend">{L("App::WorkbenchTabTrend")}</TabsTrigger>
          </TabsList>
        </Tabs>
      ) : null}

      {startedRunId ? <RecalculationProgress runId={startedRunId} onSettled={onRunSettled} /> : null}

      {view === "trend" ? (
        <IssueTrendView code={code} />
      ) : (
        <>
        {query.isError ? (
          <FormErrorSummary errors={[L("Crud:OperationFailed")]} />
        ) : query.isPending ? (
          <div className="space-y-4">
            <Skeleton className="h-28 rounded-xl" />
            <Skeleton className="h-12 rounded-xl" />
          </div>
        ) : period ? (
          <>
            {uncalculatedDays > 0 ? (
              <WorkbenchAlert
                title={L("App::WorkbenchUncalculatedDays")}
                action={
                  <PermissionGuard policy={AttendancePermissions.Calculation.Recalculate}>
                    <Button variant="outline" size="sm" onClick={() => setOpenAction("recalculate")}>
                      {L("App::WorkbenchRecalculate")}
                    </Button>
                  </PermissionGuard>
                }
              >
                {L("App::WorkbenchUncalculatedAlert", uncalculatedDays)}
              </WorkbenchAlert>
            ) : null}

            {/* 失败日只挂在重算 run 上，没有自己的列表页；「查看失败明细」就地展开那张进度卡。 */}
            {lastRunFailed > 0 && period.lastRunId && startedRunId !== period.lastRunId ? (
              <WorkbenchAlert
                title={L("App::WorkbenchLastRun")}
                action={
                  <Button
                    variant="outline"
                    size="sm"
                    onClick={() => setStartedRunId(period.lastRunId ?? null)}
                  >
                    {L("App::WorkbenchRunFailedOpen")}
                  </Button>
                }
              >
                {L("App::WorkbenchRunFailedAlert", lastRunFailed)}
              </WorkbenchAlert>
            ) : null}

            {/* 入口卡之间比区块之间紧一档：间距一样大时，入口卡、齐备度、待办清单读起来是一堆散块而不是三块。 */}
            <div className="@container !mb-5">
            {/* 放不下三组并排时【核对】独占一行，否则【等待】会单独掉到下一行 */}
            <div className="flex flex-wrap items-stretch gap-3">
              <CheckGroup
                code={code}
                setupCounts={period.setupIssues ?? {}}
                probeFailed={period.inspectionProbeFailed === true}
              />
              <AnomaliesGroup
                code={code}
                dateFrom={toDateInput(period.dateFrom)}
                dateTo={toDateInput(period.dateTo)}
                issueEmployees={period.issueEmployees ?? undefined}
                noRecord={noRecord}
              />
              <PermissionGuard policy={AttendancePermissions.Requests.Default}>
                <WaitingGroup
                  code={code}
                  dateFrom={period.dateFrom ?? ""}
                  dateTo={period.dateTo ?? ""}
                />
              </PermissionGuard>
            </div>
            </div>

            <ImportCoverageCard
              coverage={period.importCoverage ?? []}
              dateFrom={toDateInput(period.dateFrom)}
              dateTo={toDateInput(period.dateTo)}
            />

          </>
        ) : null}

        {/* 待办清单与核算异常页的按人视图是同一张表；这里默认只看还有未复核的人。
            核算异常归 `Attendance.Calculation` 策略管，与工作台本身的 `Attendance.Periods` 是两回事：
            没有这个权限的人仍要看见各类人数，只是没有表、也点不进去。 */}
        <section className="space-y-3">
          <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
            <h2 className="text-lg font-normal">{L("App::WorkbenchWorklist")}</h2>
            {/* 两个数各自完整：两边都有的人各算一次，不写合计；排班异常与【异常】卡同一个数 */}
            <p className="text-sm text-muted-foreground tabular-nums">
              {period ? L("App::WorkbenchWorklistCalculation", period.issueEmployees ?? 0) : null}
              {seesSchedule && scheduleSummary ? (
                <span> · {L("App::WorkbenchWorklistSchedule", scheduleSummary.people ?? 0)}</span>
              ) : null}
              {worklistNoRecordVisible(noRecord?.people) ? (
                <span> · {L("App::WorkbenchWorklistNoRecord", noRecord?.people ?? 0)}</span>
              ) : null}
            </p>
            <PermissionGuard policy={AttendancePermissions.Calculation.Default}>
              <Link
                to="/periods/$code/issues"
                params={{ code }}
                className="ml-auto text-sm underline-offset-4 hover:underline"
              >
                {L("App::WorkbenchWorklistAllIssues")}
              </Link>
            </PermissionGuard>
          </div>
          <PermissionGuard
            policy={AttendancePermissions.Calculation.Default}
            fallback={
              <ul className="flex flex-wrap gap-x-6 gap-y-1 text-sm">
                {ISSUE_TYPES.map((type) => (
                  <li key={type.name} className="flex items-baseline gap-2">
                    <span className="text-muted-foreground">{L(type.key)}</span>
                    <span className="tabular-nums">{period?.issueTypeCounts?.[type.name] ?? 0}</span>
                  </li>
                ))}
              </ul>
            }
          >
            <EmployeeIssueTable
              code={code}
              defaultReviewed="0"
              defaultPageSize={20}
              typeCounts={period?.issueTypeCounts}
              schedule={
                seesSchedule
                  ? {
                      offSchedulePeople: scheduleSummary?.offSchedulePeople ?? 0,
                      shiftMismatchPeople: scheduleSummary?.shiftMismatchPeople ?? 0,
                    }
                  : undefined
              }
              weComNoRecord={{ people: noRecord?.people }}
            />
          </PermissionGuard>
        </section>
        </>
      )}

      {period ? (
        <>
          <RecalculateDialog
            code={code}
            open={openAction === "recalculate"}
            onOpenChange={(open) => setOpenAction(open ? "recalculate" : null)}
            onStarted={onStarted}
          />
          <SummarizeDialog
            code={code}
            employees={period.summarizedEmployees ?? 0}
            open={openAction === "summarize"}
            onOpenChange={(open) => setOpenAction(open ? "summarize" : null)}
            onDone={onSummarized}
          />
          <CloseDialog
            code={code}
            employees={period.summarizedEmployees ?? 0}
            uncalculatedDays={period.uncalculatedDays ?? 0}
            unreviewedEmployees={unreviewedEmployees ?? 0}
            rosterMissing={rosterMissing}
            open={openAction === "close"}
            onOpenChange={(open) => setOpenAction(open ? "close" : null)}
            onDone={onClosed}
          />
          <ReopenDialog
            code={code}
            open={openAction === "reopen"}
            onOpenChange={(open) => setOpenAction(open ? "reopen" : null)}
            onDone={onReopened}
          />
          {openAction === "import" ? (
            <BulkImportDialog
              open
              onOpenChange={(open) => setOpenAction(open ? "import" : null)}
              month={`${code}-01`}
            />
          ) : null}
          {bulkMakeupOpen ? <BulkMakeupDialog code={code} onClose={() => setBulkMakeupOpen(false)} /> : null}
          {bulkExcuseOpen ? <BulkExcuseDialog code={code} onClose={() => setBulkExcuseOpen(false)} /> : null}
        </>
      ) : null}
    </section>
  );
}
