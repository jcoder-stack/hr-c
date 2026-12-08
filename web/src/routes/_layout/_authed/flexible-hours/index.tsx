import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { Upload } from "lucide-react";
import { lazy, Suspense, useState } from "react";
import { z } from "zod";
import {
  useGetApiAttendanceOvertimeMachineIssues,
  useGetApiAttendanceOvertimeMachinePersonsUnassigned,
} from "@/api/endpoints/overtime-machine/overtime-machine";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import { requirePermission } from "@/auth";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { toDateInput, todayIso } from "@/components/attendance/time";
import { formatIso, ISO_DATE, parseIso } from "@/components/date-picker/date-io";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import { OvertimeMachineImportDialog } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-import";
import { OvertimeMachineIssues } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-issues";
import { MachinePeriodContext } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-parts";
import { OvertimeMachinePersons } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-persons";
import { OvertimeMachineRules } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-rules";
import { OvertimeMachineStats } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-stats";

const DateRangePicker = lazy(() =>
  import("@/components/date-picker/date-range-picker").then((m) => ({ default: m.DateRangePicker })),
);

const TABS = ["stats", "issues", "persons", "rules"] as const;
type Tab = (typeof TABS)[number];

const searchSchema = z.object({
  tab: z.enum(TABS).optional().catch(undefined),
  from: z.iso.date().optional().catch(undefined),
  to: z.iso.date().optional().catch(undefined),
  /** 从周期工作台跳来时带的周期号，只用于「整期」与姓名链接；页面本身按日期查。 */
  period: z.string().regex(/^[A-Za-z0-9-]+$/).optional().catch(undefined),
});

/**
 * 弹性时长：按日期范围查，不属于哪个周期。BP 只有 `FlexibleHours.*`，看不到考勤，
 * 所以异常、人员对应、起算规则三个页签与导入、姓名链接都按考勤侧的权限隐藏。
 * 「今天」在 loader 里按租户时区算，免得服务端与浏览器算出不同的默认区间。
 */
export const Route = createFileRoute("/_layout/_authed/flexible-hours/")({
  validateSearch: searchSchema,
  beforeLoad: requirePermission(AttendancePermissions.FlexibleHours.Default),
  loader: ({ context }) => ({ today: todayIso(tenantTimeZone(context.appState.config)) }),
  component: FlexibleHoursPage,
});

function FlexibleHoursPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const search = Route.useSearch();
  const { today } = Route.useLoaderData();
  const navigate = useNavigate({ from: Route.fullPath });
  // 这几处接口后端要 Periods 或 Imports，BP 发了也是 403
  const managesMachine = can(AttendancePermissions.Periods.Default) || can(AttendancePermissions.Imports.Default);
  const tab: Tab = managesMachine ? (search.tab ?? "stats") : "stats";
  const [importing, setImporting] = useState(false);

  // 只有带了周期号的 HR 才读这一期，用来给出「整期」；BP 不发这个请求
  const opensPeriod = search.period !== undefined && can(AttendancePermissions.Periods.Default);
  const period = useGetApiAttendancePeriodsCode(search.period ?? "", { query: { enabled: opensPeriod } });
  const periodFrom = opensPeriod ? toDateInput(period.data?.dateFrom) : "";
  const periodTo = opensPeriod ? toDateInput(period.data?.dateTo) : "";

  // 缺一头或起止倒过来时当没带，回到本月 1 日到今天
  const given = search.from !== undefined && search.to !== undefined && search.from <= search.to;
  const from = given ? (search.from as string) : `${today.slice(0, 8)}01`;
  const to = given ? (search.to as string) : today;
  const narrowed = periodFrom !== "" && periodTo !== "" && (from !== periodFrom || to !== periodTo);

  const unassigned = useGetApiAttendanceOvertimeMachinePersonsUnassigned({ query: { enabled: managesMachine } });
  const unassignedCount = unassigned.isSuccess ? (unassigned.data.items ?? []).length : 0;
  // 只要各原因的天数，行取最少；与表的筛选无关，页签上的数不会跟着筛选跳
  const issues = useGetApiAttendanceOvertimeMachineIssues(
    { From: from, To: to, MaxResultCount: 1 },
    { query: { enabled: managesMachine } },
  );
  const issueDays = issues.isSuccess ? (issues.data.totalCount ?? 0) : undefined;

  const setTab = (next: string) =>
    void navigate({ search: (prev) => ({ ...prev, tab: next === "stats" ? undefined : (next as Tab) }), replace: true });
  const setRange = (range: { from?: string; to?: string }) =>
    void navigate({ search: (prev) => ({ ...prev, from: range.from, to: range.to }), replace: true });
  const openRules = managesMachine ? () => setTab("rules") : undefined;
  const ranged = tab === "stats" || tab === "issues";

  return (
    <MachinePeriodContext.Provider value={search.period}>
      <section className="space-y-4">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="text-2xl font-normal">{L("App::OvertimeMachine:Title")}</h1>
            <p className="text-sm text-muted-foreground tabular-nums">
              {search.period ? `${search.period} · ` : null}
              {L("App::OvertimeMachine:PageHint")}
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-3">
            {ranged ? (
              <div className="flex items-center gap-2">
                <div className="w-64">
                  <Suspense fallback={<Skeleton className="h-9 w-full" />}>
                    <DateRangePicker
                      value={{ from: parseIso(from, ISO_DATE), to: parseIso(to, ISO_DATE) }}
                      onChange={(range) => {
                        // 只点了一头时先不查，等两头齐了再换区间
                        if (range?.from && range.to) {
                          setRange({ from: formatIso(range.from, ISO_DATE), to: formatIso(range.to, ISO_DATE) });
                        }
                      }}
                    />
                  </Suspense>
                </div>
                {narrowed ? (
                  <Button type="button" size="sm" variant="ghost" onClick={() => setRange({ from: periodFrom, to: periodTo })}>
                    {L("App::OvertimeMachine:WholePeriod")}
                  </Button>
                ) : null}
              </div>
            ) : null}
            <PermissionGuard policy={AttendancePermissions.Imports.Create}>
              <Button type="button" onClick={() => setImporting(true)}>
                <Upload width={14} height={14} />
                {L("App::OvertimeMachine:Import")}
              </Button>
            </PermissionGuard>
            <PermissionGuard policy={AttendancePermissions.Imports.Default}>
              <Link to="/imports" className="text-sm text-muted-foreground underline-offset-4 hover:underline">
                {L("App::OvertimeMachine:ImportRecords")}
              </Link>
            </PermissionGuard>
            {opensPeriod && search.period ? (
              <Link
                to="/periods/$code"
                params={{ code: search.period }}
                className="text-sm text-muted-foreground underline-offset-4 hover:underline"
              >
                {L("App::BackToWorkbench")}
              </Link>
            ) : null}
          </div>
        </div>

        {managesMachine ? (
          <Tabs value={tab} onValueChange={setTab}>
            <TabsList>
              <TabsTrigger value="stats">{L("App::OvertimeMachine:StatsTab")}</TabsTrigger>
              <TabsTrigger value="issues" className="gap-1.5">
                {L("App::OvertimeMachine:IssuesTab")}
                {issueDays === undefined ? null : (
                  <StatusBadge status={issueDays > 0 ? "warning" : "neutral"} className="tabular-nums">
                    {L("App::OvertimeMachine:Days", issueDays)}
                  </StatusBadge>
                )}
              </TabsTrigger>
              <TabsTrigger value="persons" className="gap-1.5">
                {L("App::OvertimeMachine:PersonsTab")}
                {unassignedCount > 0 ? (
                  <StatusBadge status="warning" className="tabular-nums">
                    {L("App::OvertimeMachine:People", unassignedCount)}
                  </StatusBadge>
                ) : null}
              </TabsTrigger>
              <TabsTrigger value="rules">{L("App::OvertimeMachine:RulesTab")}</TabsTrigger>
            </TabsList>
            <TabsContent value="stats">
              <OvertimeMachineStats range={{ from, to }} onOpenRules={openRules} />
            </TabsContent>
            <TabsContent value="issues">
              <OvertimeMachineIssues
                range={{ from, to }}
                counts={issues.isSuccess ? (issues.data.counts ?? []) : undefined}
                onOpenRules={() => setTab("rules")}
              />
            </TabsContent>
            <TabsContent value="persons">
              <OvertimeMachinePersons />
            </TabsContent>
            <TabsContent value="rules">
              <OvertimeMachineRules />
            </TabsContent>
          </Tabs>
        ) : (
          <OvertimeMachineStats range={{ from, to }} />
        )}

        {importing ? <OvertimeMachineImportDialog onClose={() => setImporting(false)} /> : null}
      </section>
    </MachinePeriodContext.Provider>
  );
}
