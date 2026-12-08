import { PermissionGuard, useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { CalendarCheck, CircleCheck } from "lucide-react";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDayQueryKey,
  useDeleteApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviews,
  useGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDates,
  useGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDay,
} from "@/api/endpoints/schedule-anomaly/schedule-anomaly";
import type {
  JcStackAttendanceScheduleOffScheduleDateDto as DateDto,
  JcStackAttendanceScheduleOffScheduleDayRowDto as DayRow,
  JcStackAttendanceScheduleOffScheduleStatus as StatusDto,
  JcStackAttendanceScheduleScheduleAnomalyPersonDto as Person,
} from "@/api/models";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { CELL_TRIGGER_META, cellTrigger } from "@/components/attendance/cell-trigger";
import { useAttendanceGroupOptions, useDepartmentOptions } from "@/components/attendance/lookups";
import { dayOfWeek, toDateInput } from "@/components/attendance/time";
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
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import { defaultDate, OFF_SCHEDULE_STATUS } from "@/routes/_layout/_authed/periods/$code/-off-schedule";
import {
  OFF_SCHEDULE_REASON_KEYS,
  OffScheduleReviewDialog,
} from "@/routes/_layout/_authed/periods/$code/-off-schedule-review-dialog";
import { ANOMALY_KIND, rangeText } from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";
import { ScheduleBatchDialog } from "@/routes/_layout/_authed/periods/$code/-schedule-batch-dialog";
import { DAY_KIND_KEYS } from "@/routes/_layout/_authed/schedules/-roster";

const WEEKDAY_KEYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"].map((name) => `App::Weekday:${name}`);

/** `date` 是这张表当前那一天：打卡时刻要跟它比才知道是不是次日的卡。 */
type Row = DayRow & { id?: string; date?: string };

/** 个人排班弹窗与批量排班弹窗收的是「一个人 + 要排的日子」：这里的一行就是这个人的这一天。 */
function toPerson(row: DayRow, date: string): Person {
  return {
    employeeId: row.employeeId,
    employeeName: row.employeeName,
    weComAccount: row.weComAccount,
    departments: row.departments,
    attendanceGroupId: row.attendanceGroupId,
    attendanceGroupName: row.attendanceGroupName,
    days: [{ date, scheduleKind: row.scheduleKind, punchTimesLocal: row.punchTimesLocal }],
  };
}

export interface OffScheduleTabProps {
  code: string;
  onOpenPerson: (person: Person) => void;
  onScheduled: (employeeIds: string[], dates: string[]) => Promise<void>;
  /** 标为已核对或撤回之后：日期列表、当天名单与工作台汇总都要重取。 */
  onChanged: () => Promise<void>;
}

/** 「没排班有打卡」按日期分 tab：一天一张表，一人一行。 */
export function OffScheduleTab(props: OffScheduleTabProps) {
  const L = useLocalization();
  const dates = useGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDates(props.code);
  const items = dates.data?.items ?? [];
  if (dates.isError) return <p className="text-sm text-status-error">{L("App::OffSchedule:LoadFailed")}</p>;
  if (!dates.data) return <Skeleton className="h-40 w-full" />;
  if (items.length === 0) return <p className="py-6 text-sm text-muted-foreground">{L("App::ScheduleAnomaly:Empty")}</p>;
  return <OffScheduleDays {...props} dates={items} />;
}

function DateTabLabel(props: { day: DateDto }) {
  const L = useLocalization();
  const date = toDateInput(props.day.date);
  const pending = props.day.pending ?? 0;
  return (
    <>
      <span className="tabular-nums">
        {rangeText([date])} {L(WEEKDAY_KEYS[dayOfWeek(date)])}
      </span>
      {pending > 0 ? (
        <StatusBadge status="warning" className="tabular-nums">
          {pending}
        </StatusBadge>
      ) : (
        <CircleCheck aria-label={L("App::OffScheduleDay:AllDone")} width={14} height={14} className="text-status-success" />
      )}
    </>
  );
}

function DayHeader(props: { day: DateDto }) {
  const L = useLocalization();
  const kinds = props.day.kinds ?? [];
  const kindLabel = (kind: number | null | undefined) =>
    kind == null ? L("App::OffSchedule:NoSchedule") : L(DAY_KIND_KEYS[kind] ?? String(kind));
  const kindText =
    kinds.length === 1
      ? kindLabel(kinds[0].kind)
      : kinds.map((k) => L("App::ScheduleAnomaly:DepartmentPeople", kindLabel(k.kind), k.people ?? 0)).join("、");
  return (
    <p className="text-sm">
      {kindText}
      {props.day.holidayName ? <span className="ml-2">{props.day.holidayName}</span> : null}
      <span className="ml-3 text-muted-foreground tabular-nums">
        {L("App::OffScheduleDay:Counts", props.day.pending ?? 0, props.day.reviewed ?? 0)}
      </span>
    </p>
  );
}

function OffScheduleDays(props: OffScheduleTabProps & { dates: DateDto[] }) {
  const L = useLocalization();
  const { code, onOpenPerson, onChanged } = props;
  const departmentOptions = useDepartmentOptions();
  const groupOptions = useAttendanceGroupOptions();
  const showBackendError = useBackendErrorToast();
  // 标为已核对与撤回只要排班权限；排上班写完要重算，两个权限缺一个都只能做一半
  const canReview = usePermission(AttendancePermissions.Schedules.Generate);
  const canSchedule = usePermission([
    AttendancePermissions.Schedules.Generate,
    AttendancePermissions.Calculation.Recalculate,
  ]);

  const [picked, setPicked] = useState<string | null>(null);
  // 刷新后这一天可能整天都排上了班、从列表里消失，就回到默认那天
  const date =
    picked !== null && props.dates.some((day) => toDateInput(day.date) === picked) ? picked : defaultDate(props.dates);
  const current = props.dates.find((day) => toDateInput(day.date) === date);

  const [scheduling, setScheduling] = useState<Person[] | null>(null);
  const [reviewing, setReviewing] = useState<{ date: string; row: DayRow }[] | null>(null);
  const [revoking, setRevoking] = useState<{ date: string; row: DayRow } | null>(null);
  const revoke = useDeleteApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviews();

  const service = useMemo(
    () =>
      createCrudService({
        useList: createDayListHook(code, date),
        listKey: () => getGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDayQueryKey(code),
        policy: AttendancePermissions.Punches.Default,
        supportsFilter: true,
      }),
    [code, date],
  );
  const openPerson = useCallback(
    (row: DayRow) => {
      if (date) onOpenPerson(toPerson(row, date));
    },
    [onOpenPerson, date],
  );
  const askRevoke = useCallback(
    (row: DayRow) => {
      if (date) setRevoking({ date, row });
    },
    [date],
  );
  const columns = useMemo(
    () => dayColumns({ onOpen: openPerson, onRevoke: canReview ? askRevoke : null }),
    [openPerson, askRevoke, canReview],
  );
  const t = useAbpTable(service, {
    defaultPageSize: 50,
    columns,
    selectable: canReview,
    query: {
      defaults: { DepartmentId: "", AttendanceGroupId: "", Status: String(OFF_SCHEDULE_STATUS.Pending) },
    },
  });
  const { getSelectedRows, clearSelection } = t;
  const { resetPaging } = t.state;

  // 换一天回到第 1 页并清空勾选：勾选只对这一天有意义。点 tab 时当场重置，免得先按旧页码取一次新日期；
  // 没点过 tab、刷新后默认那天变了，靠 effect 补上
  const pickDate = useCallback(
    (value: string) => {
      setPicked(value);
      resetPaging();
    },
    [resetPaging],
  );
  const shownDate = useRef(date);
  useEffect(() => {
    if (shownDate.current === date) return;
    shownDate.current = date;
    resetPaging();
  }, [date, resetPaging]);
  const openSchedule = useCallback(() => {
    if (date) setScheduling(getSelectedRows().map((row) => toPerson(row, date)));
  }, [getSelectedRows, date]);
  const openReview = useCallback(() => {
    if (date) setReviewing(getSelectedRows().map((row) => ({ date, row })));
  }, [getSelectedRows, date]);

  const confirmRevoke = async () => {
    if (!revoking?.row.employeeId) return;
    try {
      await revoke.mutateAsync({ code, params: { employeeId: revoking.row.employeeId, date: revoking.date } });
      toast.success(L("App::OffScheduleDay:Revoked"));
      setRevoking(null);
      await onChanged();
    } catch (error) {
      showBackendError(error);
    }
  };

  return (
    <div className="space-y-3">
      <Tabs value={date ?? ""} onValueChange={pickDate}>
        <TabsList className="flex-wrap justify-start group-data-[orientation=horizontal]/tabs:h-auto">
          {props.dates.map((day) => (
            <TabsTrigger key={day.date} value={toDateInput(day.date)} className="flex-none gap-1.5">
              <DateTabLabel day={day} />
            </TabsTrigger>
          ))}
        </TabsList>
      </Tabs>
      {current ? <DayHeader day={current} /> : null}

      <t.Table
        empty={L("App::OffScheduleDay:Empty")}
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
          <t.queryForm.AppField name="Status">
            {(field) => (
              <field.SelectField
                label={L("App::OffScheduleDay:Status")}
                options={[
                  { value: String(OFF_SCHEDULE_STATUS.Pending), label: L("App::OffScheduleDay:Pending") },
                  { value: String(OFF_SCHEDULE_STATUS.Reviewed), label: L("App::OffScheduleDay:Reviewed") },
                  { value: "", label: L("App::All") },
                ]}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
        <t.BulkBar>
          {canSchedule ? (
            <Button size="sm" onClick={openSchedule}>
              <CalendarCheck width={14} height={14} />
              {L("App::OffScheduleDay:Schedule")}
            </Button>
          ) : null}
          <Button size="sm" variant="outline" onClick={openReview}>
            {L("App::OffScheduleDay:NoChange")}
          </Button>
        </t.BulkBar>
      </t.Table>

      <ScheduleBatchDialog
        open={scheduling !== null}
        onOpenChange={(open) => {
          if (!open) setScheduling(null);
        }}
        kind={ANOMALY_KIND.OffSchedule}
        people={scheduling ?? []}
        onScheduled={async (employeeIds, dates) => {
          clearSelection();
          await props.onScheduled(employeeIds, dates);
        }}
      />

      <OffScheduleReviewDialog
        open={reviewing !== null}
        onOpenChange={(open) => {
          if (!open) setReviewing(null);
        }}
        code={code}
        items={reviewing ?? []}
        onReviewed={async () => {
          clearSelection();
          await onChanged();
        }}
      />

      <AlertDialog
        open={revoking !== null}
        onOpenChange={(open) => {
          if (!open && !revoke.isPending) setRevoking(null);
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {L("App::OffScheduleDay:RevokeTitle", revoking?.row.employeeName ?? "", rangeText(revoking ? [revoking.date] : []))}
            </AlertDialogTitle>
            <AlertDialogDescription>{L("App::OffScheduleDay:RevokeHint")}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={revoke.isPending}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={revoke.isPending}
              onClick={(event) => {
                // AlertDialogAction 是 Radix Close：不阻止默认行为，请求发出前就关掉了
                event.preventDefault();
                void confirmRevoke();
              }}
            >
              {L("App::OffScheduleDay:Revoke")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}

function createDayListHook(code: string, date: string | null) {
  return function useDayList(params: ListParams, options?: { query?: { placeholderData?: typeof keepPreviousData } }) {
    const query = useGetApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleDay(
      code,
      {
        Date: date ?? "",
        Filter: params.Filter ? String(params.Filter) : undefined,
        DepartmentId: params.DepartmentId ? String(params.DepartmentId) : undefined,
        AttendanceGroupId: params.AttendanceGroupId ? String(params.AttendanceGroupId) : undefined,
        Status: params.Status !== undefined ? (Number(params.Status) as StatusDto) : undefined,
        SkipCount: params.SkipCount,
        MaxResultCount: params.MaxResultCount,
      },
      {
        query: {
          enabled: date !== null,
          // 只在同一天内翻页、筛选时沿用上一份数据；换了天还显示上一天的行，勾了再提交就成了「旧名单的人 × 新日期」
          placeholderData: options?.query?.placeholderData
            ? (previous, previousQuery) => (previousQuery && queryDate(previousQuery.queryKey) === date ? previous : undefined)
            : undefined,
        },
      },
    );
    const items = useMemo(
      () => (query.data?.items ?? []).map((row): Row => ({ ...row, id: row.employeeId, date: date ?? undefined })),
      [query.data, date],
    );
    return { ...query, data: { items, totalCount: query.data?.totalCount ?? 0 } };
  };
}

function queryDate(queryKey: readonly unknown[]): string | undefined {
  const params = queryKey[1] as { Date?: string } | undefined;
  return params?.Date;
}

/** 卡归属这一天、时刻却在次日的（跨零点）写「次日」。 */
function PunchesCell(props: { row: Row }) {
  const L = useLocalization();
  const punches = props.row.punchTimesLocal ?? [];
  const date = props.row.date ?? "";
  const text = punches
    .map((punch) => `${date && punch.slice(0, 10) > date ? `${L("App::NextDay")} ` : ""}${punch.slice(11, 16)}`)
    .join("、");
  return (
    <span className="tabular-nums">
      {text}
      <span className="ml-1 text-muted-foreground">{L("App::OffScheduleDay:PunchCount", punches.length)}</span>
    </span>
  );
}

function GroupCell(props: { row: Row }) {
  const L = useLocalization();
  if (props.row.attendanceGroupId) return <span>{props.row.attendanceGroupName}</span>;
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <span className="text-muted-foreground">{L("App::OffScheduleDay:NoGroup")}</span>
      {props.row.employeeId ? (
        <PermissionGuard policy={AttendancePermissions.Assignments.Create}>
          <Link
            to="/assignments"
            search={{ create: true, employeeId: props.row.employeeId }}
            className="text-primary underline-offset-4 hover:underline"
          >
            {L("App::OffScheduleDay:Assign")}
          </Link>
        </PermissionGuard>
      ) : null}
    </span>
  );
}

function StatusCell(props: { row: Row; onRevoke: ((row: DayRow) => void) | null }) {
  const L = useLocalization();
  const review = props.row.review;
  if (!review) return <StatusBadge status="warning">{L("App::OffScheduleDay:Pending")}</StatusBadge>;
  const reason = L(OFF_SCHEDULE_REASON_KEYS[review.reason ?? 0] ?? String(review.reason));
  return (
    <span className="inline-flex flex-wrap items-center gap-2">
      <StatusBadge status="success">{L("App::OffScheduleDay:Reviewed")}</StatusBadge>
      <span title={review.note ?? undefined}>
        {review.reviewerName ? `${reason} · ${review.reviewerName}` : reason}
      </span>
      {props.onRevoke ? (
        <Button
          type="button"
          variant="link"
          size="sm"
          className="h-auto p-0"
          onClick={() => props.onRevoke?.(props.row)}
        >
          {L("App::OffScheduleDay:Revoke")}
        </Button>
      ) : null}
    </span>
  );
}

const col = createAbpColumns<Row>();

function dayColumns(handlers: {
  onOpen: (row: DayRow) => void;
  onRevoke: ((row: DayRow) => void) | null;
}): TableColumnDef<Row>[] {
  return [
    col.display({
      id: "employeeName",
      header: columnHeader("App::OffSchedule:Name"),
      // 点人名打开个人排班日历：要逐天排或看这个人整月的卡时在那里处理
      meta: CELL_TRIGGER_META,
      cell: ({ row }) => (
        <button
          type="button"
          {...cellTrigger}
          className={`text-left underline-offset-4 hover:underline ${cellTrigger.className}`}
          onClick={() => handlers.onOpen(row.original)}
        >
          {row.original.employeeName}
        </button>
      ),
    }),
    col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
    col.text("departments", "App::SummaryDepartment", { enableSorting: false }),
    col.display({
      id: "group",
      header: columnHeader("App::OffSchedule:Group"),
      cell: ({ row }) => <GroupCell row={row.original} />,
    }),
    col.display({
      id: "punches",
      header: columnHeader("App::OffScheduleDay:Punches"),
      cell: ({ row }) => <PunchesCell row={row.original} />,
    }),
    col.display({
      id: "status",
      header: columnHeader("App::OffScheduleDay:Status"),
      cell: ({ row }) => <StatusCell row={row.original} onRevoke={handlers.onRevoke} />,
    }),
  ];
}
