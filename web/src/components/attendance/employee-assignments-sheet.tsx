import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { type ReactNode, useCallback, useMemo } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceAssignmentRulesQueryKey,
  useGetApiAttendanceAssignmentRules,
} from "@/api/endpoints/assignment-rule/assignment-rule";
import {
  getGetApiAttendanceAssignmentsQueryKey,
  useGetApiAttendanceAssignments,
} from "@/api/endpoints/employee-assignment/employee-assignment";
import { useGetApiAttendanceEmployeesId } from "@/api/endpoints/employee/employee";
import { useGetApiAttendanceSchedulesResolve } from "@/api/endpoints/schedule/schedule";
import type {
  JcStackAttendanceScheduleAssignmentRuleDto,
  JcStackAttendanceScheduleEmployeeAssignmentDto,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  AssignmentSourceBadge,
  DepartmentCell,
  GroupCell,
  shortId,
} from "@/components/attendance/entity-cells";
import { useConfirmPlan } from "@/components/attendance/expansion-plan-dialog";
import { isEmployeeExcluded, useRuleExclusion } from "@/components/attendance/rule-exclusion";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatPeriod, toDateInput, todayIso } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from "@/components/ui/sheet";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import {
  ASSIGNMENT_SOURCE,
  isRuleGenerated,
  periodsOverlap,
} from "@/routes/_layout/_authed/assignments/-assignment-form";

export interface EmployeeAssignmentsSheetProps {
  employeeId: string | undefined;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

/** 一名员工的分配条数是个位数量级，一页取完，抽屉里不做分页。 */
const ALL_ASSIGNMENTS = 200;

/** 规则用来把分配上的 ruleId 翻成人话，要整张表；分配规则端点分页后必须显式要满一页。 */
const ALL_RULES = 1000;

function SectionTitle(props: { children: string }) {
  return <h3 className="font-medium text-sm">{props.children}</h3>;
}

function Muted(props: { children: string }) {
  return <p className="text-muted-foreground text-sm">{props.children}</p>;
}

function AssignmentRow(props: {
  assignment: JcStackAttendanceScheduleEmployeeAssignmentDto;
  rule: JcStackAttendanceScheduleAssignmentRuleDto | undefined;
  activeToday: boolean;
  /** 规则列表已到手；未到手前 `rule` 为空只是还没加载完，不能说人家被删了。 */
  rulesLoaded: boolean;
  /** 规则取不到（已删除）时调用方给 null：没有规则可看，也没有名单可改。 */
  ruleActions: ReactNode;
}) {
  const L = useLocalization();
  const { assignment, rule } = props;
  const fromRule = isRuleGenerated(assignment.source);
  const fromRoster = assignment.source === ASSIGNMENT_SOURCE.Roster;

  return (
    <li className="space-y-1 rounded-md border border-border p-3">
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <span className="tabular-nums">
          {formatPeriod(assignment.effectiveDate, assignment.expiryDate, L("App::AssignmentNoExpiry"))}
        </span>
        <GroupCell id={assignment.attendanceGroupId} />
        <AssignmentSourceBadge source={assignment.source} />
        {props.activeToday && (
          <StatusBadge status="success">{L("App::EmployeeAssignmentsActiveToday")}</StatusBadge>
        )}
      </div>

      {fromRoster && (
        <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
          <span>{L("App::AssignmentRosterManaged")}</span>
        </div>
      )}

      {fromRule && (
        <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
          <span>{L("App::EmployeeAssignmentsFromRule")}</span>
          {rule === undefined ? (
            <span>{shortId(assignment.ruleId ?? undefined)}</span>
          ) : (
            <>
              <GroupCell id={rule.attendanceGroupId} />
              <span aria-hidden>·</span>
              {/* 标签规则没有部门，说不出「哪个部门进的组」，改说是哪个标签带进来的 */}
              {rule.tagId ? (
                <span>{rule.tagName || shortId(rule.tagId)}</span>
              ) : (
                <>
                  <DepartmentCell id={rule.departmentId ?? undefined} />
                  {rule.includeSubDepartments === true && (
                    <span>({L("App::RuleIncludeSubShort")})</span>
                  )}
                </>
              )}
            </>
          )}
        </div>
      )}

      {fromRule && rule === undefined && props.rulesLoaded && (
        <p className="text-muted-foreground text-xs">{L("App::AssignmentRuleDeleted")}</p>
      )}

      {props.ruleActions !== null && (
        <div className="flex flex-wrap items-center gap-1">{props.ruleActions}</div>
      )}

      {/* 大多数分配没有基准日覆盖，有值才显示，避免给绝大多数行加噪音。 */}
      {assignment.anchorDate && (
        <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
          <span>{L("App::AssignmentAnchorOverrideLabel")}</span>
          <span aria-hidden>·</span>
          <span className="tabular-nums">{toDateInput(assignment.anchorDate)}</span>
        </div>
      )}
    </li>
  );
}

/**
 * 单个员工的「分配与规则」只读抽屉：员工分配页与员工页共用一个入口组件。
 * 「今天按哪个组算」直接问后端的 schedules/resolve，不在浏览器里重推优先级，
 * 免得界面口径与排班生成器漂移。
 */
export function EmployeeAssignmentsSheet(props: EmployeeAssignmentsSheetProps) {
  const L = useLocalization();
  const can = usePermissionChecker();
  // resolve 端点归排班权限管，没有就整段隐藏而不是灰显一条报错。
  const canResolve = can(AttendancePermissions.Schedules.Default);
  const canUpdate = can(AttendancePermissions.Assignments.Update);
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const plan = useConfirmPlan();
  const employeeId = props.employeeId ?? "";
  const enabled = props.open && employeeId !== "";
  const timeZone = useTenantTimeZone();
  const today = todayIso(timeZone);

  const employeeQuery = useGetApiAttendanceEmployeesId(employeeId, { query: { enabled } });
  const assignmentsQuery = useGetApiAttendanceAssignments(
    { EmployeeId: employeeId, MaxResultCount: ALL_ASSIGNMENTS },
    { query: { enabled } },
  );
  const resolveQuery = useGetApiAttendanceSchedulesResolve(
    { employeeId, date: today },
    { query: { enabled: enabled && canResolve } },
  );
  const rulesQuery = useGetApiAttendanceAssignmentRules(
    { MaxResultCount: ALL_RULES },
    { query: { enabled } },
  );

  const assignments = useMemo(() => {
    const items = assignmentsQuery.data?.items ?? [];
    return [...items].sort((a, b) => (b.effectiveDate ?? "").localeCompare(a.effectiveDate ?? ""));
  }, [assignmentsQuery.data]);

  const rulesById = useMemo(() => {
    const map = new Map<string, JcStackAttendanceScheduleAssignmentRuleDto>();
    for (const rule of rulesQuery.data?.items ?? []) {
      if (rule.id !== undefined) map.set(rule.id, rule);
    }
    return map;
  }, [rulesQuery.data]);

  const afterExclusionChange = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentRulesQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentsQueryKey() });
    toast.success(L("Crud:Saved"));
  }, [queryClient, L]);

  const exclusion = useRuleExclusion({ confirm: plan.confirm, onApplied: afterExclusionChange });

  // 「查看规则」把人带去规则页，抽屉留着没有意义，跳转前先关掉。
  const viewRule = useCallback(
    (ruleId: string) => {
      props.onOpenChange(false);
      void navigate({ to: "/assignment-rules", search: { open: ruleId } });
    },
    [navigate, props.onOpenChange],
  );

  const renderRuleActions = (
    rule: JcStackAttendanceScheduleAssignmentRuleDto | undefined,
  ): ReactNode => {
    if (rule?.id === undefined) return null;
    const excluded = isEmployeeExcluded(rule, employeeId);
    return (
      <>
        <Button type="button" variant="ghost" size="sm" onClick={() => viewRule(rule.id as string)}>
          {L("App::AssignmentViewRule")}
        </Button>
        {canUpdate && (
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={exclusion.pending}
            onClick={() =>
              excluded
                ? exclusion.restore({ rule, employeeId })
                : exclusion.exclude({ rule, employeeId })
            }
          >
            {L(excluded ? "App::RuleRestore" : "App::AssignmentExcludeFromRule")}
          </Button>
        )}
      </>
    );
  };

  const employee = employeeQuery.data;
  const employeeLabel =
    employee?.employeeNo && employee.name
      ? `${employee.employeeNo} · ${employee.name}`
      : (employee?.name ?? shortId(employeeId));

  // 员工当天无任何分配且租户没配默认组时，resolve 返回 204，data 是 null 而非错误。
  const decision = resolveQuery.data;

  return (
    <Sheet open={props.open} onOpenChange={props.onOpenChange}>
      <SheetContent className="flex w-full flex-col gap-0 sm:max-w-md">
        <SheetHeader className="pr-12">
          <SheetTitle>{L("App::EmployeeAssignmentsTitle")}</SheetTitle>
          <SheetDescription>{employeeLabel}</SheetDescription>
        </SheetHeader>

        <div className="flex-1 space-y-6 overflow-y-auto px-4 pb-4">
          {canResolve && (
            <section className="space-y-2">
              <SectionTitle>{L("App::EmployeeAssignmentsToday")}</SectionTitle>
              {resolveQuery.isPending ? (
                <Skeleton className="h-6 w-48" />
              ) : resolveQuery.isError ? (
                <Muted>{L("Crud:OperationFailed")}</Muted>
              ) : decision?.attendanceGroupId ? (
                <div className="flex flex-wrap items-center gap-2 text-sm">
                  <GroupCell id={decision.attendanceGroupId} />
                  <AssignmentSourceBadge source={decision.assignmentSource} />
                </div>
              ) : (
                <Muted>{L("App::EmployeeAssignmentsTodayNone")}</Muted>
              )}
            </section>
          )}

          <section className="space-y-2">
            <SectionTitle>{L("App::EmployeeAssignmentsAll")}</SectionTitle>
            {assignmentsQuery.isPending ? (
              <Skeleton className="h-20 w-full" />
            ) : assignments.length === 0 ? (
              <Muted>{L("App::EmployeeAssignmentsNone")}</Muted>
            ) : (
              <ul className="space-y-2">
                {assignments.map((item) => (
                  <AssignmentRow
                    key={item.id}
                    assignment={item}
                    rule={item.ruleId ? rulesById.get(item.ruleId) : undefined}
                    rulesLoaded={rulesQuery.isSuccess}
                    ruleActions={
                      isRuleGenerated(item.source) && item.ruleId
                        ? renderRuleActions(rulesById.get(item.ruleId))
                        : null
                    }
                    activeToday={
                      item.effectiveDate !== undefined &&
                      periodsOverlap(
                        { effectiveDate: today, expiryDate: today },
                        { effectiveDate: item.effectiveDate, expiryDate: item.expiryDate },
                      )
                    }
                  />
                ))}
              </ul>
            )}
          </section>
        </div>
      </SheetContent>
      {plan.dialog}
    </Sheet>
  );
}
