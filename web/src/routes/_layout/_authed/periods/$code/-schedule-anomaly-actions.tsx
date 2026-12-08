import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { type ReactNode, useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import { getGetApiAttendanceIssuesByEmployeeQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey } from "@/api/endpoints/period-summary/period-summary";
import { usePostApiAttendanceRecalculationRuns } from "@/api/endpoints/recalculation/recalculation";
import {
  getGetApiAttendancePeriodsCodeScheduleAnomaliesSummaryQueryKey,
  useDeleteApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviews,
} from "@/api/endpoints/schedule-anomaly/schedule-anomaly";
import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceScheduleOffScheduleDayRowDto as DayRow,
  JcStackAttendanceScheduleScheduleAnomalyPersonDto as Person,
} from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { AttendancePermissions } from "@/permissions";
import { useFollowRecalculation } from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";
import { DayScheduleDialog } from "@/routes/_layout/_authed/periods/$code/-day-schedule-dialog";
import { OffScheduleReviewDialog } from "@/routes/_layout/_authed/periods/$code/-off-schedule-review-dialog";
import { PersonScheduleDialog } from "@/routes/_layout/_authed/periods/$code/-person-schedule-dialog";
import { ScheduleBatchDialog } from "@/routes/_layout/_authed/periods/$code/-schedule-batch-dialog";
import { ANOMALY_KIND } from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";

/** 排班异常对话框要的是名单上的那个人：姓名、账号、部门。个人视图里从汇总拿。 */
export interface ScheduleAnomalyIdentity {
  employeeId: string;
  employeeName?: string | null;
  weComAccount?: string | null;
  departments?: string | null;
}

/** 还没核对的「没排班有打卡」天：后端给了这天的没排上班的卡、且没有与之一致的核对记录。 */
export function isOffSchedulePending(day: DayDto): boolean {
  return day.offSchedule != null && day.offSchedule.review == null;
}

/** 名单行与对话框里的人按专页同一口径：组取最后一天的分配组，天带当天的排班与没排上班的卡。 */
export function anomalyPerson(identity: ScheduleAnomalyIdentity, days: DayDto[]): Person {
  const sorted = [...days].sort((a, b) => (a.date ?? "").localeCompare(b.date ?? ""));
  const last = sorted[sorted.length - 1];
  return {
    employeeId: identity.employeeId,
    employeeName: identity.employeeName,
    weComAccount: identity.weComAccount,
    departments: identity.departments,
    attendanceGroupId: last?.assignedGroupId ?? null,
    attendanceGroupName: last?.assignedGroupName ?? null,
    days: sorted.map((day) => ({
      date: day.date,
      scheduleKind: day.kind,
      shiftName: day.shiftName,
      punchTimesLocal: day.offSchedule?.punchTimesLocal ?? (day.punches ?? []).filter((p) => !p.voided).map((p) => p.atLocal ?? ""),
    })),
  };
}

/**
 * 个人视图里处理排班：异常日的不用改、排上班、改排班、撤回，以及任何一天的单日改排班与调班。对话框就是排班异常页那几个，范围限定在这一个人。
 * 排上班之后要重算这个人这几天，交给 `useFollowRecalculation` 跟到落地，日历自己刷新。
 * 权限只隐藏：标核对要排班权限，排上班还要重算权限。
 */
export function useScheduleAnomalyActions(code: string, identity: ScheduleAnomalyIdentity) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const can = usePermissionChecker();
  const showError = useBackendErrorToast();
  const follow = useFollowRecalculation(code, identity.employeeId);
  const startRun = usePostApiAttendanceRecalculationRuns().mutateAsync;
  const revokeMutation = useDeleteApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviews();
  const revokeAsync = revokeMutation.mutateAsync;
  const [reviewing, setReviewing] = useState<DayDto[] | null>(null);
  const [scheduling, setScheduling] = useState<DayDto[] | null>(null);
  const [rescheduling, setRescheduling] = useState<DayDto[] | null>(null);
  const [editing, setEditing] = useState<DayDto | null>(null);

  const canReview = can(AttendancePermissions.Schedules.Generate);
  const canSchedule = canReview && can(AttendancePermissions.Calculation.Recalculate);

  const refresh = useCallback(async () => {
    await Promise.all([
      queryClient.invalidateQueries({
        queryKey: getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(code, identity.employeeId),
      }),
      queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeScheduleAnomaliesSummaryQueryKey(code) }),
      queryClient.invalidateQueries({ queryKey: getGetApiAttendanceIssuesByEmployeeQueryKey() }),
    ]);
  }, [queryClient, code, identity.employeeId]);

  const onScheduled = useCallback(
    async (employeeIds: string[], dates: string[]) => {
      const sorted = [...dates].sort();
      const from = sorted[0];
      const to = sorted[sorted.length - 1];
      try {
        await follow("App::OffSchedule:ScheduledRecalculating", async () => {
          await startRun({ data: { from, to, employeeIds } });
          return { dateFrom: from, dateTo: to };
        });
      } catch (error) {
        showError(error);
      }
      await refresh();
    },
    [follow, startRun, showError, refresh],
  );

  const revoke = useCallback(
    async (date: string) => {
      try {
        await revokeAsync({ code, params: { employeeId: identity.employeeId, date } });
        toast.success(L("App::OffScheduleDay:Revoked"));
        await refresh();
      } catch (error) {
        showError(error);
      }
    },
    [revokeAsync, code, identity.employeeId, L, refresh, showError],
  );

  const reviewItems = useMemo(
    () =>
      (reviewing ?? []).map((day) => ({
        date: day.date ?? "",
        row: {
          employeeId: identity.employeeId,
          employeeName: identity.employeeName ?? "",
          weComAccount: identity.weComAccount,
          departments: identity.departments,
        } as DayRow,
      })),
    [reviewing, identity],
  );
  const schedulePeople = useMemo(() => (scheduling ? [anomalyPerson(identity, scheduling)] : []), [scheduling, identity]);
  const reschedulePerson = useMemo(
    () => (rescheduling ? anomalyPerson(identity, rescheduling) : null),
    [rescheduling, identity],
  );

  const dialogs: ReactNode = (
    <>
      <OffScheduleReviewDialog
        open={reviewing !== null}
        onOpenChange={(open) => (open ? undefined : setReviewing(null))}
        code={code}
        items={reviewItems}
        onReviewed={refresh}
      />
      <ScheduleBatchDialog
        open={scheduling !== null}
        onOpenChange={(open) => (open ? undefined : setScheduling(null))}
        kind={ANOMALY_KIND.OffSchedule}
        people={schedulePeople}
        onScheduled={onScheduled}
      />
      <PersonScheduleDialog
        code={code}
        person={reschedulePerson}
        kind={ANOMALY_KIND.ShiftMismatch}
        onOpenChange={(open) => (open ? undefined : setRescheduling(null))}
        onScheduled={onScheduled}
      />
      <DayScheduleDialog
        code={code}
        employeeId={identity.employeeId}
        employeeName={identity.employeeName}
        day={editing}
        onOpenChange={(open) => (open ? undefined : setEditing(null))}
        onScheduled={onScheduled}
      />
    </>
  );

  return {
    canReview,
    canSchedule,
    revoking: revokeMutation.isPending,
    review: (days: DayDto[]) => setReviewing(days),
    schedule: (days: DayDto[]) => setScheduling(days),
    reschedule: (days: DayDto[]) => setRescheduling(days),
    editDay: (day: DayDto) => setEditing(day),
    revoke,
    dialogs,
  };
}
