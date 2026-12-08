import type { Localize } from "@jcoder-stack/abp-react/react";
import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useMemo, useState } from "react";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";
import { shiftColorClass } from "@/components/attendance/shift-color";
import { isPendingNote, SHIFT_MATCH_NOTE_KEYS, type ShiftMatchNote } from "@/components/attendance/shift-match";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { cn } from "@/lib/utils";
import { cellSource, cellSourceKey, DAY_KIND, DAY_KIND_KEYS, type RosterCell } from "@/routes/_layout/_authed/schedules/-roster";
import { type RosterShift, toRosterShift } from "@/routes/_layout/_authed/schedules/-roster-shift";

/** 班次 id → 在本视图里按排班天数的名次，「改这天」据此把本视图用到的班次排在前面。 */
export type ShiftRanks = Map<string, number>;

const ALL_SHIFTS = { MaxResultCount: 1000 };

/** 全部班次的摘要，与 `useShiftOptions` 同一个请求，react-query 只取一次。 */
export function useRosterShifts(): RosterShift[] {
  const { data } = useGetApiAttendanceShifts(ALL_SHIFTS);
  return useMemo(() => (data?.items ?? []).map(toRosterShift), [data]);
}

/** 「08:00-12:00、13:30-17:30」「08:00 ~ 09:00 到岗」「不定时」：弹层与抽屉里班次名下面那一行。 */
export function shiftTimes(L: Localize, shift: RosterShift): string {
  if (shift.kind === "free") return L("App::Roster:FreeTimes");
  if (shift.kind === "flex") return shift.arrive ? L("App::Roster:ArriveBetween", shift.arrive.start, shift.arrive.end) : "";
  const at = (clock: { time: string; nextDay: boolean }) =>
    clock.nextDay ? `${L("App::NextDay")}${clock.time}` : clock.time;
  return shift.segments.map((s) => `${at(s.start)}-${at(s.end)}`).join(L("App::ListSeparator"));
}

const CHIP = "inline-flex h-6 min-w-12 items-center justify-center rounded-md px-1.5 text-sm whitespace-nowrap tabular-nums";

/** 班次块：固定班写上班时刻，弹性班、自由打卡写类型；颜色是班次自己的，换部门、换周不变。 */
export function ShiftChip(props: { shift: RosterShift | undefined; className?: string }) {
  const L = useLocalization();
  const { shift } = props;
  const text = !shift
    ? "—"
    : shift.kind === "fixed"
      ? (shift.start ?? "—")
      : L(shift.kind === "flex" ? "App::Roster:Chip:Flex" : "App::Roster:Chip:Free");
  return (
    <span
      className={cn(CHIP, "font-medium", shiftColorClass(shift?.color), props.className)}
    >
      {text}
    </span>
  );
}

/** 一格「这天是什么」：班次块、休、调休、假日、待定、未生成六选一。 */
export function DayChip(props: {
  cell: RosterCell;
  note: ShiftMatchNote | null;
  shift: RosterShift | undefined;
  className?: string;
}) {
  const L = useLocalization();
  const { cell } = props;
  const plain = (text: string, extra: string) => <span className={cn(CHIP, extra, props.className)}>{text}</span>;
  if (cell.inactive) return plain(L("App::Roster:NotEmployed"), "text-xs text-muted-foreground");
  if (cell.kind === null) return plain(L("App::Roster:NotGenerated"), "text-xs text-muted-foreground");
  if (cell.kind === DAY_KIND.RestDay || cell.kind === DAY_KIND.CompensatoryRest)
    return plain(L("App::Roster:Rest"), "text-muted-foreground");
  if (cell.kind === DAY_KIND.PaidRestDay)
    return plain(L("App::Roster:Chip:PaidRest"), "bg-status-success/15 font-medium text-status-success");
  if (cell.kind !== DAY_KIND.ScheduledWorkday)
    return plain(L("App::Roster:Chip:Holiday"), "bg-status-warning/15 font-medium text-status-warning");
  if (props.note && isPendingNote(props.note))
    return plain(L("App::Roster:Chip:Pending"), "border border-dashed border-muted-foreground text-muted-foreground");
  return <ShiftChip shift={props.shift} className={props.className} />;
}

/** 格子右上角：实心点是人改过，空心圈是班次按打卡或单据匹配出来的。 */
export function CellMarker(props: { cell: RosterCell; note: ShiftMatchNote | null; className?: string }) {
  if (cellSource(props.cell) === "override") return <span aria-hidden className={cn("size-1.5 rounded-full bg-primary", props.className)} />;
  if (props.note && !isPendingNote(props.note))
    return (
      <span
        aria-hidden
        className={cn("size-1.5 rounded-full border border-muted-foreground bg-card", props.className)}
      />
    );
  return null;
}

/** 「这天是什么」与「为什么这样排」两句：弹层、抽屉与格子的悬停提示共用。 */
export function describeCell(
  L: Localize,
  cell: RosterCell,
  note: ShiftMatchNote | null,
  shift: RosterShift | undefined,
): { what: string; why: string } {
  if (cell.inactive) return { what: L("App::Roster:NotEmployed"), why: L("App::Roster:NotEmployedWhy") };
  let what: string;
  if (cell.kind === null) what = L("App::Roster:NotGenerated");
  else if (cell.kind === DAY_KIND.ScheduledWorkday)
    what = note && isPendingNote(note) ? L("App::Roster:Pending") : (shift?.name ?? "—");
  else what = L(DAY_KIND_KEYS[cell.kind] ?? "App::DayKind:RestDay");

  let why = L(cellSourceKey(cell));
  if (cell.kind !== null && cell.overrideId !== null && cell.reason) why = L("App::Roster:WhyReason", why, cell.reason);
  else if (note) why = L(SHIFT_MATCH_NOTE_KEYS[note]);
  return { what, why };
}

/**
 * 改这天的选项：先改成哪个班次（可搜），再「不上班」两种，人改过的再给撤销。
 * 网格的弹层与单人抽屉的行内展开共用这一份。
 */
export function DayEditor(props: {
  cell: RosterCell;
  shifts: RosterShift[];
  ranks: ShiftRanks;
  busy: boolean;
  onSetShift: (shiftId: string) => void;
  onSetRest: (paid?: boolean) => void;
  onClearOverride: (overrideId: string) => void;
}) {
  const L = useLocalization();
  const [query, setQuery] = useState("");
  const { cell } = props;
  const q = query.trim().toLowerCase();
  // 本视图用到的班次排前面：改班多半是在这几个之间换
  const shifts = useMemo(
    () =>
      props.shifts
        .filter((s) => !q || s.name.toLowerCase().includes(q))
        .sort((a, b) => (props.ranks.get(a.id) ?? Infinity) - (props.ranks.get(b.id) ?? Infinity)),
    [props.shifts, props.ranks, q],
  );
  const overrideId = cell.overrideId;
  return (
    <div className="space-y-3">
      <div className="space-y-1.5">
        <div className="text-xs font-medium text-muted-foreground">{L("App::Roster:ToShift")}</div>
        <Input
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          placeholder={L("App::Roster:SearchShift")}
          aria-label={L("App::Roster:SearchShift")}
          className="h-8"
        />
        <div className="max-h-56 space-y-0.5 overflow-y-auto">
          {shifts.map((shift) => {
            const current = cell.kind === DAY_KIND.ScheduledWorkday && cell.shiftId === shift.id;
            return (
              <button
                key={shift.id}
                type="button"
                disabled={props.busy}
                aria-current={current || undefined}
                onClick={() => props.onSetShift(shift.id)}
                className={cn(
                  "flex w-full items-center gap-2.5 rounded-md px-2 py-1.5 text-left hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none disabled:opacity-50",
                  current && "bg-row-selected",
                )}
              >
                <ShiftChip shift={shift} className="min-w-14 shrink-0" />
                <span className="min-w-0">
                  <span className="block truncate text-sm">{shift.name}</span>
                  <span className="block truncate text-xs text-muted-foreground">{shiftTimes(L, shift)}</span>
                </span>
              </button>
            );
          })}
        </div>
      </div>
      <div className="space-y-1.5">
        <div className="text-xs font-medium text-muted-foreground">{L("App::Roster:Off")}</div>
        <div className="flex flex-wrap gap-2">
          <Button type="button" variant="outline" size="sm" disabled={props.busy} onClick={() => props.onSetRest()}>
            {L("App::DayKind:RestDay")}
          </Button>
          <Button type="button" variant="outline" size="sm" disabled={props.busy} onClick={() => props.onSetRest(true)}>
            {L("App::DayKind:PaidRestDay")}
          </Button>
        </div>
      </div>
      {overrideId !== null && (
        <div className="border-t pt-3">
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={props.busy}
            onClick={() => props.onClearOverride(overrideId)}
          >
            {L("App::Roster:ClearOverride")}
          </Button>
        </div>
      )}
    </div>
  );
}
