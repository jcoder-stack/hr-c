import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useId, useMemo, useState } from "react";
import { useGetApiAttendancePeriodsCodeEmployeesEmployeeId } from "@/api/endpoints/period-summary/period-summary";
import { usePostApiAttendanceScheduleOverridesBatch } from "@/api/endpoints/schedule-override/schedule-override";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";
import type {
  JcStackAttendanceScheduleScheduleAnomalyPersonDto as Person,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import { postApiAttendanceScheduleOverridesBatchBodyReasonMax } from "@/api/schemas/schedule-override/schedule-override";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { CALENDAR_WEEKDAY_KEYS, CalendarGrid } from "@/components/attendance/calendar-grid";
import { dayOfWeek, toDateInput } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { Textarea } from "@/components/ui/textarea";
import {
  dialogDiff,
  litDates,
  type PendingGroup,
  pendingAssignments,
  REST,
  restDatesIn,
  targetsOf,
  unscheduledDates,
} from "@/routes/_layout/_authed/periods/$code/-person-schedule";
import { PunchDayCell } from "@/routes/_layout/_authed/periods/$code/-punch-day-cell";
import {
  LegendButton,
  punchDimmed,
  punchLegendItems,
  punchLegendKeys,
} from "@/routes/_layout/_authed/periods/$code/-punch-legend";
import { dayShiftOf, shiftCrossesMidnight, shiftOptionLabel } from "@/routes/_layout/_authed/periods/$code/-punch-shifts";
import { overrideBody } from "@/routes/_layout/_authed/periods/$code/-schedule-batch-dialog";
import {
  ANOMALY_KIND,
  type AnomalyKind,
  overrideRequests,
  rangeSummary,
  rangeText,
} from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";

const WEEKDAY_KEYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"].map((name) => `App::Weekday:${name}`);

/**
 * 一个人要排几种班（如两天白班、两天晚班）时用：格子与图例就是个人日历的「打卡 + 排班对比」，
 * 用图例筛出要改的天再「选中亮着的天」或逐格点，选班次「先记下」，可做多组，最后一次写成例外排班并重算这个人。
 * 班次没有默认值：这类人的考勤组默认班次多半就是排错的那个。
 */
export function PersonScheduleDialog(props: {
  code: string;
  person: Person | null;
  /** 从哪一类名单点开的：说明文字与「选中亮着的天」里的休息日都按这一类的名单走。 */
  kind: AnomalyKind;
  onOpenChange: (open: boolean) => void;
  onScheduled: (employeeIds: string[], dates: string[]) => void | Promise<void>;
}) {
  return (
    <Dialog open={props.person !== null} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-5xl">
        {props.person?.employeeId ? (
          <PersonScheduleForm
            key={props.person.employeeId}
            code={props.code}
            person={props.person}
            kind={props.kind}
            onClose={() => props.onOpenChange(false)}
            onScheduled={props.onScheduled}
          />
        ) : null}
      </DialogContent>
    </Dialog>
  );
}

function PersonScheduleForm(props: {
  code: string;
  person: Person;
  kind: AnomalyKind;
  onClose: () => void;
  onScheduled: (employeeIds: string[], dates: string[]) => void | Promise<void>;
}) {
  const L = useLocalization();
  const reasonId = useId();
  const showBackendError = useBackendErrorToast();
  const employeeId = props.person.employeeId as string;
  const view = useGetApiAttendancePeriodsCodeEmployeesEmployeeId(props.code, employeeId);
  const shifts = useGetApiAttendanceShifts({ MaxResultCount: 1000 }).data?.items ?? [];
  const create = usePostApiAttendanceScheduleOverridesBatch();
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [filter, setFilter] = useState<ReadonlySet<string>>(new Set());
  const [shift, setShift] = useState("");
  const [groups, setGroups] = useState<PendingGroup[]>([]);
  const [reason, setReason] = useState("");
  const [reasonInvalid, setReasonInvalid] = useState(false);
  const [submitting, setSubmitting] = useState(false);

  const days = view.data?.days ?? [];
  const byDate = useMemo(() => new Map(days.map((day) => [toDateInput(day.date), day])), [days]);
  const pending = useMemo(() => pendingAssignments(groups), [groups]);
  const listed = useMemo(
    () => new Set((props.person.days ?? []).map((day) => toDateInput(day.date)).filter(Boolean)),
    [props.person.days],
  );
  const noScheduleDates = useMemo(() => new Set(unscheduledDates(days, [...listed])), [days, listed]);
  const shiftById = useMemo(() => new Map(shifts.map((shift) => [shift.id ?? "", shift])), [shifts]);
  const crossesOf = (id: string) => {
    const shift = shiftById.get(id);
    return shift ? shiftCrossesMidnight(shift) : null;
  };
  const diffOf = (day: DayDto) => dialogDiff(day, pending.get(toDateInput(day.date)), crossesOf);
  const lit = litDates(days, filter, diffOf, listed);
  const shiftName = (value: string) =>
    value === REST ? L("App::DayKind:RestDay") : (shiftById.get(value)?.name ?? value);
  // 本人考勤组用到的班次排在前面：多半是在这几个班次之间换；跨零点的标「夜班」，与格子角标同一口径
  const ownShifts = new Set(days.map((day) => day.shiftName).filter(Boolean));
  const shiftOptions = shifts
    .filter((shift) => shift.id)
    .map((shift) => ({
      value: shift.id as string,
      label: shiftOptionLabel(shift, L("App::LegendNightShift")),
      own: ownShifts.has(shift.name ?? ""),
    }))
    .sort((a, b) => Number(b.own) - Number(a.own));
  const toggleFilter = (key: string) =>
    setFilter((current) => {
      const next = new Set(current);
      if (!next.delete(key)) next.add(key);
      return next;
    });

  const toggle = (date: string) =>
    setSelected((current) => {
      const next = new Set(current);
      if (!next.delete(date)) next.add(date);
      return next;
    });

  const addPending = () => {
    if (selected.size === 0 || shift === "") return;
    setGroups((current) => [...current, { dates: [...selected].sort(), shift }]);
    setSelected(new Set());
    setShift("");
  };

  const submit = async () => {
    const trimmed = reason.trim();
    if (trimmed === "") {
      setReasonInvalid(true);
      return;
    }
    setSubmitting(true);
    const written: string[] = [];
    try {
      for (const request of overrideRequests(targetsOf(employeeId, pending))) {
        try {
          await create.mutateAsync({ data: overrideBody(request, trimmed) });
          written.push(request.from, request.to);
        } catch (error) {
          showBackendError(error);
        }
      }
    } finally {
      setSubmitting(false);
    }
    if (written.length === 0) return;
    props.onClose();
    await props.onScheduled([employeeId], written);
  };

  const period = view.data?.period;
  const titleDates = (() => {
    const dates = [...listed].sort();
    if (dates.length === 0) return props.code;
    if (dates.length === 1) return `${rangeText(dates)} ${L(WEEKDAY_KEYS[dayOfWeek(dates[0])])}`;
    const summary = rangeSummary(dates);
    return L(
      summary.truncated ? "App::PersonSchedule:TitleDaysMore" : "App::PersonSchedule:TitleDays",
      summary.text,
      dates.length,
    );
  })();
  return (
    <>
      <DialogHeader>
        <DialogTitle>
          {L("App::PersonSchedule:Title", props.person.employeeName ?? "", titleDates)}
        </DialogTitle>
        <DialogDescription>
          {L(
            props.kind === ANOMALY_KIND.ShiftMismatch
              ? "App::PersonSchedule:HintMismatch"
              : "App::PersonSchedule:HintOffSchedule",
            listed.size,
          )}
        </DialogDescription>
      </DialogHeader>

      <div className="space-y-3 text-sm">
        {view.isPending || !period?.dateFrom || !period.dateTo ? (
          <Skeleton className="h-64 w-full" />
        ) : (
          <CalendarGrid
            weekdayKeys={CALENDAR_WEEKDAY_KEYS}
            from={period.dateFrom}
            to={period.dateTo}
            renderDay={(date) => {
              const day = byDate.get(date);
              // 当天没有排班行多半是没有考勤组：按员工写的例外排班不会生效，排了也是白排，所以只标出来、不让选
              if (!day) {
                return noScheduleDates.has(date) ? (
                  <div className="flex h-20 flex-col items-start gap-1 rounded-md border border-dashed border-status-warning p-2 text-xs text-muted-foreground">
                    <span className="text-base tabular-nums">{date.slice(8, 10)}</span>
                    <span className="line-clamp-2">{L("App::PersonSchedule:NoGroupDay")}</span>
                  </div>
                ) : (
                  <div className="h-20 rounded-md border border-dashed p-2 text-sm text-muted-foreground tabular-nums">
                    {date.slice(8, 10)}
                  </div>
                );
              }
              const shift = dayShiftOf(day);
              const diff = diffOf(day);
              const pendingShift = pending.get(date);
              return (
                <PunchDayCell
                  day={day}
                  shift={shift}
                  compare
                  diff={diff}
                  dimmed={punchDimmed(filter, punchLegendKeys(shift, diff), true, diff)}
                  checked={selected.has(date)}
                  pendingSchedule={pendingShift === undefined ? undefined : shiftName(pendingShift)}
                  onSelect={() => toggle(date)}
                />
              );
            }}
          />
        )}

        <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
          {punchLegendItems(L, true).map(([key, swatch, label]) => (
            <LegendButton
              key={key}
              active={filter.has(key)}
              onToggle={() => toggleFilter(key)}
              swatch={swatch}
              label={label}
            />
          ))}
          {filter.size > 0 ? (
            <button
              type="button"
              onClick={() => setFilter(new Set())}
              className="px-2 py-0.5 underline-offset-4 hover:underline"
            >
              {L("App::ClearFilter")}
            </button>
          ) : null}
          {lit.length > 0 ? (
            <Button type="button" variant="outline" size="sm" className="ml-auto" onClick={() => setSelected(new Set(lit))}>
              {L("App::PersonSchedule:SelectLit", lit.length)}
            </Button>
          ) : null}
        </div>

        {noScheduleDates.size > 0 ? (
          <p className="text-status-warning">{L("App::PersonSchedule:NoGroupHint", noScheduleDates.size)}</p>
        ) : null}

        <div className="flex flex-wrap items-end gap-2">
          <div className="space-y-1">
            <Label>{L("App::PersonSchedule:SelectedDays", selected.size)}</Label>
            <Select value={shift} onValueChange={setShift}>
              <SelectTrigger className="w-72">
                <SelectValue placeholder={L("App::ScheduleAnomaly:PickShift")} />
              </SelectTrigger>
              <SelectContent>
                {shiftOptions.map((option) => (
                  <SelectItem key={option.value} value={option.value}>
                    {option.label}
                  </SelectItem>
                ))}
                <SelectItem value={REST}>{L("App::DayKind:RestDay")}</SelectItem>
              </SelectContent>
            </Select>
          </div>
          <Button type="button" variant="outline" disabled={selected.size === 0 || shift === ""} onClick={addPending}>
            {L("App::PersonSchedule:AddPending")}
          </Button>
        </div>

        {groups.length > 0 ? (
          <div className="space-y-1">
            <p className="text-muted-foreground">{L("App::PersonSchedule:PendingTitle")}</p>
            <ul className="space-y-1 rounded-md border border-border p-2">
              {groups.map((group, i) => {
                const rest = restDatesIn(group.dates, days);
                return (
                  <li key={`${group.shift}-${group.dates.join()}`} className="space-y-0.5">
                    <div className="flex flex-wrap items-baseline gap-2">
                      <span className="tabular-nums">{rangeText(group.dates)}</span>
                      <span>→ {shiftName(group.shift)}</span>
                      <button
                        type="button"
                        className="text-xs text-muted-foreground underline-offset-4 hover:underline"
                        onClick={() => setGroups((current) => current.filter((_, index) => index !== i))}
                      >
                        {L("App::PersonSchedule:Undo")}
                      </button>
                    </div>
                    {rest.length > 0 ? (
                      <p className="text-xs text-status-warning">{L("App::PersonSchedule:RestDaysHint", rangeText(rest))}</p>
                    ) : null}
                  </li>
                );
              })}
            </ul>
          </div>
        ) : null}

        <div className="space-y-1">
          <Label htmlFor={reasonId}>
            {L("App::OffSchedule:Reason")}
            <span className="text-destructive">*</span>
          </Label>
          <Textarea
            id={reasonId}
            value={reason}
            placeholder={L("App::PersonSchedule:ReasonPlaceholder")}
            maxLength={postApiAttendanceScheduleOverridesBatchBodyReasonMax}
            aria-invalid={reasonInvalid || undefined}
            onChange={(event) => {
              setReason(event.target.value);
              if (event.target.value.trim() !== "") setReasonInvalid(false);
            }}
          />
          {reasonInvalid ? <p className="text-sm text-destructive">{L("App::OffSchedule:ReasonRequired")}</p> : null}
        </div>
      </div>

      <DialogFooter>
        <Button type="button" variant="ghost" onClick={props.onClose}>
          {L("Form:Cancel")}
        </Button>
        <Button type="button" disabled={pending.size === 0 || submitting} onClick={() => void submit()}>
          {L("App::PersonSchedule:Confirm", pending.size)}
        </Button>
      </DialogFooter>
    </>
  );
}
