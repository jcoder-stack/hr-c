import { PermissionGuard, useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { ChevronLeft, ChevronRight } from "lucide-react";
import { useCallback, useEffect, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceSchedulesRosterQueryKey,
  useGetApiAttendanceSchedulesRoster,
  usePostApiAttendanceSchedulesGenerate,
} from "@/api/endpoints/schedule/schedule";
import {
  useDeleteApiAttendanceScheduleOverridesId,
  usePostApiAttendanceScheduleOverridesBatch,
} from "@/api/endpoints/schedule-override/schedule-override";
import type {
  JcStackAttendanceScheduleRosterEmployeeDto,
  JcStackAttendanceScheduleScheduleOverrideKind,
  JcStackAttendanceScheduleScheduleOverrideScope,
} from "@/api/models";
import { getApiAttendanceSchedulesRosterQueryFilterMax } from "@/api/schemas/schedule/schedule";
import { requirePermission } from "@/auth";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useDepartmentOptions, useShiftOptions } from "@/components/attendance/lookups";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { addDays, todayIso } from "@/components/attendance/time";
import { FormErrorSummary } from "@/components/form/form-error-summary";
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
import { Input } from "@/components/ui/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { EmployeeRosterSheet } from "@/routes/_layout/_authed/schedules/-employee-roster-sheet";
import {
  OverrideDialog,
  type OverrideFormValues,
} from "@/routes/_layout/_authed/schedules/-override-dialog";
import {
  ALL_DEPARTMENTS,
  dateRange,
  indexRoster,
  OVERRIDE_KIND,
  OVERRIDE_SCOPE_EMPLOYEE,
  type RosterFilter,
  rosterQuery,
  rosterStats,
  rowHas,
  shiftsInView,
  twoWeekWindow,
} from "@/routes/_layout/_authed/schedules/-roster";
import { RosterGrid, RosterLegend } from "@/routes/_layout/_authed/schedules/-roster-grid";
import { useRosterShifts } from "@/routes/_layout/_authed/schedules/-roster-parts";

export const Route = createFileRoute("/_layout/_authed/schedules/")({
  beforeLoad: requirePermission(AttendancePermissions.Schedules.Default),
  component: SchedulesPage,
});

/** 找人输入停下来这么久才查，免得每敲一个字查一次。 */
const SEARCH_DELAY_MS = 300;

/** 视图固定两周，翻页整周对齐；后端拒绝超过 62 天的区间，这里也不给放大窗口的入口。 */
const WINDOW_DAYS = 14;

const SCOPE_EMPLOYEE = OVERRIDE_SCOPE_EMPLOYEE as JcStackAttendanceScheduleScheduleOverrideScope;

function SchedulesPage() {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const departmentOptions = useDepartmentOptions();
  const shiftList = useRosterShifts();
  const shifts = useMemo(() => new Map(shiftList.map((shift) => [shift.id, shift])), [shiftList]);
  const shiftOptions = useShiftOptions();
  const canGenerate = usePermission(AttendancePermissions.Schedules.Generate);

  const [departmentId, setDepartmentId] = useState("");
  const [keyword, setKeyword] = useState("");
  const [searched, setSearched] = useState("");
  useEffect(() => {
    const timer = setTimeout(() => setSearched(keyword), SEARCH_DELAY_MS);
    return () => clearTimeout(timer);
  }, [keyword]);
  const timeZone = useTenantTimeZone();
  const today = todayIso(timeZone);
  const [from, setFrom] = useState(() => twoWeekWindow(todayIso(timeZone)).from);
  const [filter, setFilter] = useState<RosterFilter | null>(null);
  const [bulkOpen, setBulkOpen] = useState(false);
  const [generateOpen, setGenerateOpen] = useState(false);
  // 点人名打开的单人纵向视图。存整个 dto 而不是 id：抽屉标题要工号与部门，而 employees 会随
  // 部门/窗口切换重建，按 id 去里面找会在切换那一帧取到 undefined，抽屉标题闪一下空。
  const [openEmployee, setOpenEmployee] =
    useState<JcStackAttendanceScheduleRosterEmployeeDto | undefined>(undefined);
  const to = addDays(from, WINDOW_DAYS - 1);
  const thisWindow = twoWeekWindow(today).from;

  // 部门选项异步到达，先落到第一个部门，否则页面开着一张空网格等人操作
  useEffect(() => {
    if (!departmentId && departmentOptions.length > 0) setDepartmentId(departmentOptions[0].value);
  }, [departmentId, departmentOptions]);

  const query = useMemo(() => rosterQuery(departmentId, searched, from, to), [departmentId, searched, from, to]);
  const roster = useGetApiAttendanceSchedulesRoster(query ?? {}, {
    query: { enabled: query !== null },
  });

  const employees = useMemo(() => roster.data?.employees ?? [], [roster.data]);
  const index = useMemo(() => indexRoster(roster.data ?? {}), [roster.data]);
  const dates = useMemo(() => dateRange(from, WINDOW_DAYS), [from]);
  const allIds = useMemo(() => employees.map((employee) => employee.id ?? ""), [employees]);
  const stats = useMemo(() => rosterStats(allIds, index, dates, today), [allIds, index, dates, today]);
  const inView = useMemo(() => shiftsInView(allIds, index, dates, today), [allIds, index, dates, today]);
  const ranks = useMemo(() => new Map(inView.map((item, i) => [item.shiftId, i])), [inView]);
  const shownEmployees = useMemo(
    () =>
      filter === null
        ? employees
        : employees.filter((employee) => rowHas(index.get(employee.id ?? ""), dates, today, filter)),
    [employees, filter, index, dates, today],
  );

  const invalidateRoster = useCallback(() => {
    void queryClient.invalidateQueries({
      queryKey: getGetApiAttendanceSchedulesRosterQueryKey(),
    });
  }, [queryClient]);

  const showBackendError = useBackendErrorToast();
  // 后端写完覆盖会立即重算受影响的日排班，前端只需失效 roster，不必自己合并
  const batch = usePostApiAttendanceScheduleOverridesBatch({
    mutation: { onSuccess: invalidateRoster },
  });
  const removeOverride = useDeleteApiAttendanceScheduleOverridesId({
    mutation: {
      onSuccess: () => {
        invalidateRoster();
        toast.success(L("App::Roster:OverrideCleared"));
      },
      onError: showBackendError,
    },
  });
  const generate = usePostApiAttendanceSchedulesGenerate({
    mutation: {
      onSuccess: (result) => {
        invalidateRoster();
        // 空的默认日历不拦生成，但排出来的班和配置正确时长得一模一样——不在这里说，
        // 就要等到那一年春节当天才有人发现它被排成了工作日
        const emptyYears = result.emptyDefaultCalendarYears ?? [];
        if (emptyYears.length > 0) {
          toast.warning(L("App::ScheduleEmptyCalendarYears", emptyYears.join("、")));
          return;
        }
        toast.success(L("App::Roster:Generated"));
      },
      onError: showBackendError,
    },
  });

  const batchMutate = batch.mutate;
  const removeMutate = removeOverride.mutate;

  const setCell = useCallback(
    (employeeId: string, date: string, kind: number, shiftId?: string) => {
      batchMutate(
        {
          data: {
            scope: SCOPE_EMPLOYEE,
            targetIds: [employeeId],
            from: date,
            to: date,
            kind: kind as JcStackAttendanceScheduleScheduleOverrideKind,
            shiftId,
          },
        },
        {
          onSuccess: () => toast.success(L("App::Roster:Overridden", 1)),
          onError: showBackendError,
        },
      );
    },
    [batchMutate, L, showBackendError],
  );

  const onSetShift = useCallback(
    (employeeId: string, date: string, shiftId: string) =>
      setCell(employeeId, date, OVERRIDE_KIND.ScheduledWorkday, shiftId),
    [setCell],
  );
  const onSetRest = useCallback(
    (employeeId: string, date: string, paid?: boolean) =>
      setCell(employeeId, date, paid ? OVERRIDE_KIND.PaidRestDay : OVERRIDE_KIND.RestDay),
    [setCell],
  );
  const onClearOverride = useCallback((id: string) => removeMutate({ id }), [removeMutate]);

  const batchAsync = batch.mutateAsync;
  const submitBulk = useCallback(
    async (value: OverrideFormValues) => {
      await batchAsync({
        data: {
          scope: SCOPE_EMPLOYEE,
          targetIds: value.employeeIds,
          from: value.range.from,
          to: value.range.to,
          kind: Number(value.kind) as JcStackAttendanceScheduleScheduleOverrideKind,
          shiftId:
            value.kind === String(OVERRIDE_KIND.ScheduledWorkday) ? value.shiftId : undefined,
          reason: value.reason.trim() || undefined,
        },
      });
      setBulkOpen(false);
      toast.success(L("App::Roster:Overridden", value.employeeIds.length));
    },
    [batchAsync, L],
  );

  const viewEmployees = useMemo(
    () =>
      employees
        .filter((employee) => employee.id)
        .map((employee) => ({
          value: employee.id ?? "",
          label: employee.employeeNo
            ? `${employee.employeeNo} · ${employee.name ?? ""}`
            : (employee.name ?? employee.id ?? ""),
        })),
    [employees],
  );
  const employeeIds = useMemo(
    () => viewEmployees.map((option) => option.value),
    [viewEmployees],
  );

  // 空视图（部门无在职员工、roster 未加载完或加载失败）不能打开确认框：
  // employeeIds 为空时后端把「生成排班」解读成「全员重算」，会误伤整个租户。
  const onOpenGenerate = useCallback(() => {
    if (employeeIds.length === 0) {
      toast.error(L("App::Roster:NothingToGenerate"));
      return;
    }
    setGenerateOpen(true);
  }, [employeeIds, L]);

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Roster:Title")}</h1>

      <div className="flex flex-wrap items-center gap-2">
        <Select
          value={departmentId}
          onValueChange={(next) => {
            setDepartmentId(next);
            setFilter(null);
          }}
        >
          <SelectTrigger className="w-56" aria-label={L("App::Roster:Department")}>
            <SelectValue placeholder={L("App::Roster:Department")} />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL_DEPARTMENTS}>{L("App::Roster:AllDepartments")}</SelectItem>
            {departmentOptions.map((option) => (
              <SelectItem key={option.value} value={option.value}>
                {option.label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Input
          type="search"
          className="w-56"
          value={keyword}
          placeholder={L("App::Roster:SearchPerson")}
          aria-label={L("App::Roster:SearchPerson")}
          maxLength={getApiAttendanceSchedulesRosterQueryFilterMax}
          onChange={(event) => {
            setKeyword(event.target.value);
            setFilter(null);
          }}
        />

        <div className="inline-flex h-9 items-center overflow-hidden rounded-md border bg-card">
          <Button
            type="button"
            variant="ghost"
            className="h-full rounded-none"
            onClick={() => setFrom(addDays(from, -WINDOW_DAYS))}
          >
            <ChevronLeft width={14} height={14} />
            {L("App::Roster:PrevTwoWeeks")}
          </Button>
          <span className="flex h-full items-center border-x px-3 text-sm font-medium tabular-nums">
            {`${from} ~ ${to}`}
          </span>
          <Button
            type="button"
            variant="ghost"
            className="h-full rounded-none"
            onClick={() => setFrom(addDays(from, WINDOW_DAYS))}
          >
            {L("App::Roster:NextTwoWeeks")}
            <ChevronRight width={14} height={14} />
          </Button>
        </div>
        {from !== thisWindow && (
          <Button type="button" variant="ghost" onClick={() => setFrom(thisWindow)}>
            {L("App::Roster:ThisWeek")}
          </Button>
        )}

        <div className="ms-auto flex items-center gap-2">
          <PermissionGuard policy={AttendancePermissions.Schedules.Generate}>
            <Button
              type="button"
              variant="outline"
              disabled={generate.isPending}
              onClick={onOpenGenerate}
            >
              {L("App::Roster:Generate")}
            </Button>
            <Button type="button" onClick={() => setBulkOpen(true)}>
              {L("App::Roster:BulkOverride")}
            </Button>
            <AlertDialog open={generateOpen} onOpenChange={setGenerateOpen}>
              <AlertDialogContent>
                <AlertDialogHeader>
                  <AlertDialogTitle>{L("App::Roster:Generate")}</AlertDialogTitle>
                  <AlertDialogDescription>
                    {L("App::Roster:GenerateConfirm", employeeIds.length, from, to)}
                  </AlertDialogDescription>
                </AlertDialogHeader>
                <AlertDialogFooter>
                  <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
                  <AlertDialogAction
                    disabled={employeeIds.length === 0}
                    onClick={() => generate.mutate({ data: { employeeIds, from, to } })}
                  >
                    {L("App::Roster:Generate")}
                  </AlertDialogAction>
                </AlertDialogFooter>
              </AlertDialogContent>
            </AlertDialog>
          </PermissionGuard>
        </div>
      </div>

      {roster.isError ? (
        <div className="flex flex-col gap-3">
          <FormErrorSummary errors={[L("App::Roster:LoadFailed")]} />
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="self-start"
            onClick={() => roster.refetch()}
          >
            {L("Crud:Retry")}
          </Button>
        </div>
      ) : query === null && departmentId === ALL_DEPARTMENTS ? (
        <p className="text-sm text-muted-foreground">{L("App::Roster:SearchPersonHint")}</p>
      ) : roster.isPending && query !== null ? (
        <Skeleton className="h-64 w-full" />
      ) : (
        <>
        <RosterStats count={employees.length} stats={stats} filter={filter} onFilter={setFilter} />
        <RosterGrid
          employees={shownEmployees}
          index={index}
          dates={dates}
          shifts={shifts}
          shiftList={shiftList}
          ranks={ranks}
          today={today}
          canEdit={canGenerate}
          busy={batch.isPending || removeOverride.isPending}
          onSetShift={onSetShift}
          onSetRest={onSetRest}
          onClearOverride={onClearOverride}
          onOpenEmployee={setOpenEmployee}
        />
        </>
      )}

      <RosterLegend inView={inView} shifts={shifts} />

      <EmployeeRosterSheet
        employee={openEmployee}
        dates={dates}
        row={openEmployee ? index.get(openEmployee.id ?? "") : undefined}
        shifts={shifts}
        shiftList={shiftList}
        ranks={ranks}
        today={today}
        canEdit={canGenerate}
        busy={batch.isPending || removeOverride.isPending}
        onSetShift={onSetShift}
        onSetRest={onSetRest}
        onClearOverride={onClearOverride}
        onClose={() => setOpenEmployee(undefined)}
      />

      {bulkOpen && (
        <OverrideDialog
          open
          onOpenChange={setBulkOpen}
          shiftOptions={shiftOptions}
          viewEmployees={viewEmployees}
          viewRange={{ from, to }}
          submit={submitBulk}
        />
      )}
    </section>
  );
}

const STAT_KEYS: Record<RosterFilter, string> = {
  override: "App::Roster:StatOverride",
  pending: "App::Roster:StatPending",
  notGenerated: "App::Roster:StatNotGenerated",
};

/** 本视图几人、各类格子几格；点一类只看有这类格子的人，再点一次或点「显示全部」复原。 */
function RosterStats(props: {
  count: number;
  stats: Record<RosterFilter, number>;
  filter: RosterFilter | null;
  onFilter: (filter: RosterFilter | null) => void;
}) {
  const L = useLocalization();
  return (
    <div className="flex flex-wrap items-center gap-2 text-sm">
      <span className="inline-flex h-8 items-center gap-1.5 rounded-full border bg-card px-3">
        <b className="font-semibold tabular-nums">{props.count}</b>
        {L("App::Roster:StatPeople")}
      </span>
      {(["override", "pending", "notGenerated"] as const).map((key) => {
        const active = props.filter === key;
        const n = props.stats[key];
        const count = (
          <b className={cn("font-semibold tabular-nums", key !== "override" && n > 0 && "text-status-warning")}>{n}</b>
        );
        // 0 格没有可筛的人，不做成按钮：灰掉的按钮会让人反复点
        if (n === 0 && !active) {
          return (
            <span key={key} className="inline-flex h-8 items-center gap-1.5 rounded-full border px-3 text-muted-foreground">
              {count}
              {L(STAT_KEYS[key])}
            </span>
          );
        }
        return (
          <button
            key={key}
            type="button"
            aria-pressed={active}
            onClick={() => props.onFilter(active ? null : key)}
            className={cn(
              "inline-flex h-8 items-center gap-1.5 rounded-full border bg-card px-3 hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none",
              active && "border-primary bg-row-selected",
            )}
          >
            {count}
            {L(STAT_KEYS[key])}
          </button>
        );
      })}
      {props.filter !== null && (
        <Button type="button" variant="ghost" size="sm" onClick={() => props.onFilter(null)}>
          {L("App::Roster:ShowAll")}
        </Button>
      )}
    </div>
  );
}
