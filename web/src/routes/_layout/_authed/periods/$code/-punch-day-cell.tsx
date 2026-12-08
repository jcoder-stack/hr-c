import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { Check } from "lucide-react";
import type {
  JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as MachineDayDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import { DayCell as CalendarDayCell } from "@/components/attendance/calendar-grid";
import { isPendingNote, SHIFT_MATCH_NOTE_KEYS, shiftMatchNote } from "@/components/attendance/shift-match";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import { cn } from "@/lib/utils";
import { isRestKind, machinePunchesText } from "@/routes/_layout/_authed/periods/-day-calendar";
import { DAY_KIND_KEYS } from "@/routes/_layout/_authed/periods/-employee-days";
import { punchSourceKey } from "@/components/attendance/punch-source";
import { timeOfDay } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import type {
  DayShift,
  ScheduleDiff,
  ShiftLabel,
  UnpairedPunch,
} from "@/routes/_layout/_authed/periods/$code/-punch-shifts";

/** 日 / 夜标签与图例共用一套配色：取 status-* token 的淡底，不另配颜色。 */
export const SHIFT_TAG_CLASS: Record<ShiftLabel, string> = {
  day: "bg-status-warning/15 text-status-warning",
  night: "bg-status-info/15 text-status-info",
};

export const SHIFT_LABEL_KEYS: Record<ShiftLabel, string> = {
  day: "App::ShiftLabel:Day",
  night: "App::ShiftLabel:Night",
};

export const SCHEDULE_DIFF_KEYS: Record<ScheduleDiff, string> = {
  nightOnDayShift: "App::ScheduleDiff:NightOnDayShift",
  dayOnNightShift: "App::ScheduleDiff:DayOnNightShift",
  workedOnRest: "App::ScheduleDiff:WorkedOnRest",
  nightTailOnDayShift: "App::ScheduleDiff:NightTailOnDayShift",
  shiftMismatch: "App::ScheduleDiff:ShiftMismatch",
};

export function ShiftTag(props: { label: ShiftLabel }) {
  const L = useLocalization();
  return (
    <span className={cn("rounded px-1.5 text-xs leading-5", SHIFT_TAG_CLASS[props.label])}>
      {L(SHIFT_LABEL_KEYS[props.label])}
    </span>
  );
}

/** 「19:40–08:03+1」：下班卡在次日时带 +1（隔两天 +2），格子窄，不写「次日」两个字。 */
export function spanText(shift: DayShift): string | null {
  if (!shift.span) return null;
  const { start, end, endDayOffset } = shift.span;
  return `${start}–${end}${endDayOffset > 0 ? `+${endDayOffset}` : ""}`;
}

function unpairedText(punch: UnpairedPunch, L: Localize): string {
  const time = timeOfDay(punch.atLocal);
  const reason =
    punch.side === null
      ? "App::PunchNoSide"
      : punch.side === 0
        ? "App::PunchNoCheckOut"
        : "App::PunchNoCheckIn";
  const side =
    punch.side === null
      ? ""
      : ` ${L(punch.side === 0 ? "App::PunchType:CheckIn" : "App::PunchType:CheckOut")}`;
  return `${time}${side}（${L(reason)}）`;
}

/** 排班行写班次名，按打卡匹配的带上来源，班次待定的只写注记；休息类日子没有班次，写日类型。 */
export function scheduleText(day: DayDto, L: Localize, today: string): string {
  if (day.shiftName && !isRestKind(day.kind)) {
    const note = shiftMatchNote(day.decidedBy, day.date ?? "", today);
    if (!note) return day.shiftName;
    if (isPendingNote(note)) return L(SHIFT_MATCH_NOTE_KEYS[note]);
    return L("App::ShiftMatch:WithNote", day.shiftName, L(SHIFT_MATCH_NOTE_KEYS[note]));
  }
  const key = day.kind === undefined ? undefined : DAY_KIND_KEYS[day.kind];
  return key ? L(key) : "—";
}

export function PunchDayCell(props: {
  day: DayDto;
  shift: DayShift;
  compare: boolean;
  diff: ScheduleDiff | null;
  dimmed: boolean;
  selectedDate?: string;
  /** 个人排班弹窗的多选：打勾加外框，红框照样画——一次选很多天，得还看得出哪些不符。 */
  checked?: boolean;
  /** 个人排班弹窗里记下、还没保存的新班次名：第二行改写它，浮层留原排班。 */
  pendingSchedule?: string;
  onSelect: (day: DayDto) => void;
  /** 这天的加班打卡（个人页传入）：另起一行列卡，不进主行的出勤起止。 */
  machine?: MachineDayDto;
  tall?: boolean;
}) {
  const L = useLocalization();
  const today = todayIso(useTenantTimeZone());
  const { day, shift, compare, diff } = props;
  const date = day.date ?? "";
  const selected = props.selectedDate === date;
  const rest = isRestKind(day.kind);
  const span = spanText(shift);
  const unpaired = shift.unpaired.map((punch) => unpairedText(punch, L)).join("、");
  // 格子只放得下两行：开了排班对比时第二行让给排班，未配对的卡在浮层里仍看得到
  const pending = props.pendingSchedule;
  const secondary = compare
    ? L("App::ScheduleLine", pending ?? scheduleText(day, L, today))
    : unpaired || undefined;

  const machinePunches = machinePunchesText(props.machine, L);

  const tooltip = () => (
    <div className="space-y-1">
      <div className="tabular-nums">{date}</div>
      {compare ? <div>{L("App::ScheduleLine", pending ?? scheduleText(day, L, today))}</div> : null}
      {pending ? <div className="text-muted-foreground">{L("App::PersonSchedule:OriginalSchedule", scheduleText(day, L, today))}</div> : null}
      {(day.punches ?? []).map((punch) => {
        const at = punch.atLocal ?? "";
        const nextDay = at.slice(0, 10) > date;
        const side =
          punch.side == null
            ? L("App::PunchNoSide")
            : L(punch.side === 0 ? "App::PunchType:CheckIn" : "App::PunchType:CheckOut");
        const source = punchSourceKey(punch);
        return (
          <div
            key={punch.id ?? at}
            className={cn("tabular-nums", punch.voided || punch.superseded ? "line-through text-muted-foreground" : undefined)}
          >
            {nextDay ? `${L("App::NextDay")} ` : ""}
            {timeOfDay(at)} {side}
            {source ? ` · ${L(source)}` : ""}
          </div>
        );
      })}
      {machinePunches ? <div className="text-status-info tabular-nums">{machinePunches}</div> : null}
      {diff ? <div className="text-status-error">{L(SCHEDULE_DIFF_KEYS[diff])}</div> : null}
    </div>
  );

  return (
    <CalendarDayCell
      date={date}
      ariaLabel={[
        date,
        shift.label ? L(SHIFT_LABEL_KEYS[shift.label]) : null,
        span,
        unpaired || null,
        machinePunches,
        diff ? L(SCHEDULE_DIFF_KEYS[diff]) : null,
      ]
        .filter(Boolean)
        .join(" ")}
      label={span ?? (rest ? scheduleText(day, L, today) : undefined)}
      secondary={secondary}
      extra={machinePunches ?? undefined}
      tall={props.tall}
      secondaryClassName={pending ? "text-accent-foreground" : undefined}
      fill={pending ? "bg-accent" : rest ? "bg-muted text-muted-foreground" : "border-border"}
      // 正在复核的那天要始终认得出：不叠红框（会盖掉选中框）也不变淡，差异写在浮层里
      className={
        selected
          ? undefined
          : cn(
              diff ? "ring-1 ring-status-error" : undefined,
              props.checked ? "outline-2 outline-offset-2 outline-foreground" : undefined,
              props.dimmed && !props.checked && !pending ? "opacity-20" : undefined,
            )
      }
      selected={selected}
      onClick={() => props.onSelect(day)}
      tooltip={tooltip}
      overlay={
        <>
          {props.checked ? <Check aria-hidden className="absolute top-2.5 left-8 size-3.5" /> : null}
          {shift.label ? (
            <span className="absolute top-2 right-2">
              <ShiftTag label={shift.label} />
            </span>
          ) : null}
        </>
      }
    />
  );
}
