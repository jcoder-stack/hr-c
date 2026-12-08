import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueries } from "@tanstack/react-query";
import { useId, useMemo, useState } from "react";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";
import {
  postApiAttendanceScheduleOverridesBatchPreview,
  usePostApiAttendanceScheduleOverridesBatch,
} from "@/api/endpoints/schedule-override/schedule-override";
import type {
  JcStackAttendanceScheduleBatchScheduleOverrideDto as BatchOverrideDto,
  JcStackAttendanceScheduleScheduleAnomalyPersonDto as Person,
  JcStackAttendanceScheduleScheduleOverrideKind as OverrideKind,
  JcStackAttendanceScheduleScheduleOverridePlanDayDto as PlanDay,
  JcStackAttendanceScheduleScheduleOverridePlanDto as PlanDto,
  JcStackAttendanceScheduleScheduleOverrideScope as OverrideScope,
} from "@/api/models";
import { postApiAttendanceScheduleOverridesBatchBodyReasonMax } from "@/api/schemas/schedule-override/schedule-override";
import { abpErrorMessage } from "@/components/abp/crud/abp-form-errors";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { toDateInput } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Textarea } from "@/components/ui/textarea";
import {
  coverageShortfall,
  departmentCounts,
  shiftSpan,
  splitByGroup,
} from "@/routes/_layout/_authed/periods/$code/-off-schedule";
import { shiftOptionLabel } from "@/routes/_layout/_authed/periods/$code/-punch-shifts";
import {
  ANOMALY_KIND,
  type AnomalyKind,
  FOLLOW_GROUP,
  type OverrideRequest,
  overrideRequests,
  rangeText,
  type ScheduleTarget,
  scheduleTargets,
} from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";
import {
  DAY_KIND_KEYS,
  OVERRIDE_KIND,
  OVERRIDE_SCOPE_EMPLOYEE,
} from "@/routes/_layout/_authed/schedules/-roster";

/** 与 lookups 的下拉同一组参数，命中同一份缓存。 */
const ALL_SHIFTS = { MaxResultCount: 1000 };

export function scheduleLabel(
  kind: number | null | undefined,
  shiftName: string | null | undefined,
  L: Localize,
): string {
  if (kind == null) return L("App::OffSchedule:NoSchedule");
  const label = L(DAY_KIND_KEYS[kind] ?? String(kind));
  return shiftName ? `${label} · ${shiftName}` : label;
}

function PlanDayLine(props: { day: PlanDay }) {
  const L = useLocalization();
  const { day } = props;
  const who = day.weComAccount ? `${day.employeeName}（${day.weComAccount}）` : day.employeeName;
  const note = day.closed
    ? L("App::OffSchedule:RowClosed")
    : day.unresolved
      ? L("App::OffSchedule:RowUnresolved")
      : day.toKind == null
        ? L("App::OffSchedule:PreviewNoEffect")
        : null;
  return (
    <li className="space-y-0.5 border-b border-border py-1.5 last:border-b-0">
      <div className="flex flex-wrap items-baseline gap-x-2">
        <span>{who}</span>
        <span className="text-muted-foreground">
          {scheduleLabel(day.fromKind, day.fromShiftName, L)} →{" "}
          {day.changed
            ? scheduleLabel(day.toKind, day.toShiftName, L)
            : L("App::OffSchedule:PreviewUnchanged")}
        </span>
      </div>
      {note ? <p className="text-xs text-status-warning">{note}</p> : null}
    </li>
  );
}

export interface ScheduleBatchDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** 哪一类：没排班有打卡默认随考勤组，班次与打卡不符没有默认、必须选班次。 */
  kind: AnomalyKind;
  /** 勾选的那几个人，各带要排的日子（与当天的卡）；对话框打开期间不变。 */
  people: Person[];
  onScheduled: (employeeIds: string[], dates: string[]) => void | Promise<void>;
}

/** 每次打开按勾选重挂，班次与备注不会带到下一批人。 */
export function ScheduleBatchDialog(props: ScheduleBatchDialogProps) {
  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-xl">
        {props.open ? <ScheduleBatchForm {...props} /> : null}
      </DialogContent>
    </Dialog>
  );
}

export function overrideBody(request: OverrideRequest, reason?: string): BatchOverrideDto {
  return {
    scope: OVERRIDE_SCOPE_EMPLOYEE as OverrideScope,
    targetIds: request.employeeIds,
    from: request.from,
    to: request.to,
    kind: (request.shiftId ? OVERRIDE_KIND.ScheduledWorkday : OVERRIDE_KIND.RestDay) as OverrideKind,
    shiftId: request.shiftId && request.shiftId !== FOLLOW_GROUP ? request.shiftId : undefined,
    reason,
  };
}

function ScheduleBatchForm(props: ScheduleBatchDialogProps) {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  const reasonId = useId();
  const shifts = useGetApiAttendanceShifts(ALL_SHIFTS).data?.items;
  const followsGroup = props.kind === ANOMALY_KIND.OffSchedule;
  // 班次与打卡不符时考勤组的默认班次正是排错的那个，不给默认值，HR 必须自己选
  const [shift, setShift] = useState(followsGroup ? FOLLOW_GROUP : "");
  const [reason, setReason] = useState("");
  const [reasonInvalid, setReasonInvalid] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const create = usePostApiAttendanceScheduleOverridesBatch();

  const shiftById = useMemo(() => new Map((shifts ?? []).map((item) => [item.id ?? "", item])), [shifts]);
  const peopleById = useMemo(() => new Map(props.people.map((person) => [person.employeeId ?? "", person])), [props.people]);
  // 没有考勤组的人排了也不生效：单列出来，只写其余的人，不因为这几个人让整批确认不了
  const { withGroup, noGroup } = useMemo(() => splitByGroup(props.people), [props.people]);
  const explicitShiftId = shift === FOLLOW_GROUP || shift === "" ? null : shift;
  const shiftChosen = followsGroup || explicitShiftId !== null;
  const targets = useMemo(() => scheduleTargets(withGroup, explicitShiftId), [withGroup, explicitShiftId]);
  const requests = useMemo(() => (shiftChosen ? overrideRequests(targets) : []), [targets, shiftChosen]);
  const byShift = useMemo(() => shiftSummary(targets, peopleById), [targets, peopleById]);
  const uncovered = useMemo(
    () =>
      targets.flatMap((target) => {
        const person = peopleById.get(target.employeeId);
        const targetShift = target.shiftId ? shiftById.get(target.shiftId) : undefined;
        if (!person || !targetShift) return [];
        const short = (person.days ?? []).some((day) =>
          coverageShortfall(day.punchTimesLocal ?? [], targetShift, toDateInput(day.date)),
        );
        return short ? [person] : [];
      }),
    [targets, peopleById, shiftById],
  );
  const nightLabel = L("App::LegendNightShift");
  const shiftName = (id: string | null) => {
    if (!id) return L("App::DayKind:RestDay");
    if (id === FOLLOW_GROUP) return L("App::OffSchedule:FollowGroup");
    const found = shiftById.get(id);
    return found ? shiftOptionLabel(found, nightLabel) : id;
  };

  // 备注不影响会怎么变，不进预览的请求与缓存键：否则每敲一个字就重算一遍
  const previews = useQueries({
    queries: requests.map((request) => ({
      queryKey: ["schedule-anomaly-preview", request.key, request.employeeIds],
      queryFn: () => postApiAttendanceScheduleOverridesBatchPreview(overrideBody(request)),
      staleTime: 0,
      gcTime: 0,
    })),
  });
  const previewing = shiftChosen && previews.some((p) => p.isFetching);
  const previewFailed = previews.find((p) => p.isError);
  const ready = shiftChosen && previews.every((p) => p.data !== undefined);
  const sum = (pick: (plan: PlanDto) => number | undefined) =>
    previews.reduce((total, p) => total + (p.data ? (pick(p.data) ?? 0) : 0), 0);
  const changed = sum((p) => p.changedDays);
  const closed = sum((p) => p.closedDays);
  const unresolved = sum((p) => p.unresolvedDays);

  const submit = async () => {
    const trimmed = reason.trim();
    if (trimmed === "") {
      setReasonInvalid(true);
      return;
    }
    setSubmitting(true);
    const scheduled = new Set<string>();
    const dates = new Set<string>();
    try {
      // 逐批写：一批被拒不连累已写进去的那几批，重算只给真写进去的人
      for (const request of requests) {
        try {
          await create.mutateAsync({ data: overrideBody(request, trimmed) });
          for (const id of request.employeeIds) scheduled.add(id);
          dates.add(request.from);
          dates.add(request.to);
        } catch (error) {
          showBackendError(error);
        }
      }
    } finally {
      setSubmitting(false);
    }
    if (scheduled.size === 0) return;
    props.onOpenChange(false);
    await props.onScheduled([...scheduled], [...dates]);
  };

  return (
    <>
      <DialogHeader>
        <DialogTitle>{L("App::ScheduleAnomaly:DialogTitle", props.people.length)}</DialogTitle>
        <DialogDescription>
          {L(followsGroup ? "App::ScheduleAnomaly:DialogHintOffSchedule" : "App::ScheduleAnomaly:DialogHintMismatch")}
        </DialogDescription>
      </DialogHeader>

      <div className="space-y-4">
        <div className="space-y-2">
          <Label>{L("App::OffSchedule:Shift")}</Label>
          <Select value={shift} onValueChange={setShift}>
            <SelectTrigger className="w-full">
              <SelectValue placeholder={L("App::ScheduleAnomaly:PickShift")} />
            </SelectTrigger>
            <SelectContent>
              {followsGroup ? (
                <SelectItem value={FOLLOW_GROUP}>{L("App::OffSchedule:FollowGroup")}</SelectItem>
              ) : null}
              {(shifts ?? []).map((item) =>
                item.id ? (
                  <SelectItem key={item.id} value={item.id}>
                    {shiftOptionLabel(item, nightLabel)}
                  </SelectItem>
                ) : null,
              )}
            </SelectContent>
          </Select>
        </div>

        <div className="space-y-2">
          <Label htmlFor={reasonId}>{L("App::OffSchedule:Reason")}</Label>
          <Textarea
            id={reasonId}
            value={reason}
            maxLength={postApiAttendanceScheduleOverridesBatchBodyReasonMax}
            placeholder={L(
              followsGroup ? "App::ScheduleAnomaly:ReasonPlaceholder" : "App::PersonSchedule:ReasonPlaceholder",
            )}
            aria-invalid={reasonInvalid || undefined}
            onChange={(event) => {
              setReason(event.target.value);
              if (event.target.value.trim() !== "") setReasonInvalid(false);
            }}
          />
          {reasonInvalid ? (
            <p className="text-sm text-destructive">{L("App::OffSchedule:ReasonRequired")}</p>
          ) : null}
        </div>

        <div className="max-h-96 space-y-3 overflow-y-auto text-sm">
          <ExcludedPeople people={noGroup} note={L("App::ScheduleAnomaly:NoGroupExcluded", noGroup.length)} />
          {shiftChosen && byShift.length > 0 ? (
            <ul className="space-y-2">
              {byShift.map((row) => {
                const found = row.shiftId ? shiftById.get(row.shiftId) : undefined;
                const span = found ? shiftSpan(found) : null;
                return (
                  <li key={row.shiftId ?? "rest"} className="space-y-0.5">
                    <p>
                      {shiftName(row.shiftId)}
                      {span ? (
                        <span className="ml-2 tabular-nums">
                          {span.start}–{span.endNextDay ? `${L("App::NextDay")} ` : ""}
                          {span.end}
                        </span>
                      ) : null}
                      <span className="ml-2 text-muted-foreground">
                        {L("App::ScheduleAnomaly:People", row.people)}
                      </span>
                    </p>
                    <p className="text-muted-foreground">
                      {row.departments
                        .map((d) => L("App::ScheduleAnomaly:DepartmentPeople", d.department || "—", d.people))
                        .join("、")}
                    </p>
                  </li>
                );
              })}
            </ul>
          ) : null}
          {shiftChosen && uncovered.length > 0 ? (
            <details>
              <summary className="cursor-pointer text-status-warning">
                {L("App::ScheduleAnomaly:Uncovered", uncovered.length)}
              </summary>
              <p className="mt-1 text-muted-foreground">{uncovered.map(personLabel).join("、")}</p>
            </details>
          ) : null}
          {!shiftChosen ? null : previewFailed ? (
            <p className="text-status-error">
              {abpErrorMessage(previewFailed.error) ?? L("App::OffSchedule:PreviewFailed")}
            </p>
          ) : previewing ? (
            <p className="text-muted-foreground">{L("App::OffSchedule:Previewing")}</p>
          ) : requests.length > 0 ? (
            <>
              {closed > 0 ? <p className="text-status-warning">{L("App::OffSchedule:PreviewClosed", closed)}</p> : null}
              {unresolved > 0 ? (
                <p className="text-status-warning">{L("App::OffSchedule:PreviewUnresolved", unresolved)}</p>
              ) : null}
              {ready && changed === 0 ? (
                <p className="text-muted-foreground">{L("App::OffSchedule:NothingChanges")}</p>
              ) : null}
              <details>
                <summary className="cursor-pointer text-muted-foreground">
                  {L("App::ScheduleAnomaly:PreviewDetails", targets.length, changed)}
                </summary>
                <div className="mt-2 space-y-3">
                  {requests.map((request, i) => (
                    <BatchPreview
                      key={request.key}
                      title={L(
                        "App::OffSchedule:BatchHeader",
                        rangeText([request.from, request.to]),
                        shiftName(request.shiftId),
                      )}
                      plan={previews[i]?.data}
                    />
                  ))}
                </div>
              </details>
            </>
          ) : null}
        </div>
      </div>

      <DialogFooter>
        <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
          {L("Form:Cancel")}
        </Button>
        <Button
          type="button"
          disabled={withGroup.length === 0 || !ready || changed === 0 || previewing || submitting}
          onClick={() => void submit()}
        >
          {L("App::OffSchedule:Confirm")}
        </Button>
      </DialogFooter>
    </>
  );
}

const personLabel = (row: Person) =>
  row.weComAccount ? `${row.employeeName}（${row.weComAccount}）` : (row.employeeName ?? "");

/** 预览先按「班次 × 部门」数人数：一大批人时 HR 要看的是哪些部门排成了什么班，逐人明细折叠在下面。 */
function shiftSummary(targets: ScheduleTarget[], peopleById: Map<string, Person>) {
  const byShift = new Map<string | null, Person[]>();
  for (const target of targets) {
    const person = peopleById.get(target.employeeId);
    if (!person) continue;
    byShift.set(target.shiftId, [...(byShift.get(target.shiftId) ?? []), person]);
  }
  return [...byShift].map(([shiftId, people]) => ({
    shiftId,
    people: people.length,
    departments: departmentCounts(people),
  }));
}

/** 排不了的人：不发请求，列名字与原因，让 HR 知道这几个人没排上。 */
function ExcludedPeople(props: { people: Person[]; note: string }) {
  if (props.people.length === 0) return null;
  return (
    <div className="space-y-1">
      <p className="text-status-warning">{props.note}</p>
      <p className="text-muted-foreground">{props.people.map(personLabel).join("、")}</p>
    </div>
  );
}

function BatchPreview(props: { title: string; plan: PlanDto | undefined }) {
  const L = useLocalization();
  const plan = props.plan;
  if (!plan) return null;
  return (
    <div className="space-y-1">
      <p>
        {props.title}
        <span className="ml-2 text-muted-foreground">
          {L(
            "App::OffSchedule:PreviewSummary",
            plan.employees ?? 0,
            plan.changedDays ?? 0,
            plan.unchangedDays ?? 0,
          )}
        </span>
      </p>
      <ul className="rounded-md border border-border px-3">
        {(plan.days ?? []).map((day) => (
          <PlanDayLine key={`${day.employeeId}-${day.date}`} day={day} />
        ))}
      </ul>
    </div>
  );
}
