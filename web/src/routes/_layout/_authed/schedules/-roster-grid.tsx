import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { JcStackAttendanceScheduleRosterEmployeeDto } from "@/api/models";
import { type ShiftMatchNote, shiftMatchNote } from "@/components/attendance/shift-match";
import { dayOfWeek } from "@/components/attendance/time";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { cn } from "@/lib/utils";
import { DAY_KIND, type RosterCell, type RosterIndex } from "@/routes/_layout/_authed/schedules/-roster";
import {
  CellMarker,
  DayChip,
  DayEditor,
  describeCell,
  ShiftChip,
  type ShiftRanks,
} from "@/routes/_layout/_authed/schedules/-roster-parts";
import type { RosterShift } from "@/routes/_layout/_authed/schedules/-roster-shift";

export const WEEKDAY_KEYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"].map((name) => `App::Weekday:${name}`);

export const isWeekend = (date: string) => dayOfWeek(date) === 0 || dayOfWeek(date) === 6;

export const EMPTY_CELL: RosterCell = { kind: null, shiftId: null, decidedBy: null, overrideId: null, fromClerk: false };

/** 「11/18」：网格表头与抽屉里的日期，年份在页头的区间里已经有了。 */
export const shortDate = (date: string) => `${date.slice(5, 7)}/${date.slice(8, 10)}`;

/** 上班日的班次来源注记；休息类日子与未生成的格不匹配班次。 */
export function cellMatchNote(cell: RosterCell, date: string, today: string): ShiftMatchNote | null {
  return cell.kind === DAY_KIND.ScheduledWorkday ? shiftMatchNote(cell.decidedBy, date, today) : null;
}

export interface DayActions {
  busy: boolean;
  onSetShift: (employeeId: string, date: string, shiftId: string) => void;
  onSetRest: (employeeId: string, date: string, paid?: boolean) => void;
  onClearOverride: (overrideId: string) => void;
}

export interface RosterGridProps extends DayActions {
  employees: JcStackAttendanceScheduleRosterEmployeeDto[];
  index: RosterIndex;
  dates: string[];
  shifts: Map<string, RosterShift>;
  shiftList: RosterShift[];
  ranks: ShiftRanks;
  /** 租户时区的今天：表头高亮，班次待定的天也按它分「待定」与「已按默认班次判」。 */
  today: string;
  canEdit: boolean;
  onOpenEmployee: (employee: JcStackAttendanceScheduleRosterEmployeeDto) => void;
}

const employeeTitle = (employee: JcStackAttendanceScheduleRosterEmployeeDto) =>
  employee.name || employee.employeeNo || "";

function RosterCellButton(
  props: Omit<RosterGridProps, "employees" | "index" | "dates" | "onOpenEmployee"> & {
    employee: JcStackAttendanceScheduleRosterEmployeeDto;
    date: string;
    cell: RosterCell;
    weekStart: boolean;
  },
) {
  const L = useLocalization();
  const { cell, employee, date } = props;
  const employeeId = employee.id ?? "";
  const note = cellMatchNote(cell, date, props.today);
  const shift = cell.shiftId ? props.shifts.get(cell.shiftId) : undefined;
  const { what, why } = describeCell(L, cell, note, shift);
  const tdClass = cn("border-b p-0 text-center", isWeekend(date) && "bg-muted/40", props.weekStart && "border-l-2");

  const body = (
    <span className="relative flex h-11 w-full items-center justify-center px-1">
      <DayChip cell={cell} note={note} shift={shift} />
      <CellMarker cell={cell} note={note} className="absolute top-1.5 right-1.5" />
    </span>
  );

  if (!props.canEdit || !employeeId || cell.inactive) {
    return (
      <td className={tdClass} title={`${what} · ${why}`}>
        {body}
      </td>
    );
  }

  return (
    <td className={tdClass}>
      <Popover>
        <PopoverTrigger asChild>
          <button
            type="button"
            title={`${what} · ${why}`}
            aria-label={`${employeeTitle(employee)} ${date} ${what}`}
            className="w-full cursor-pointer rounded-sm hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
          >
            {body}
          </button>
        </PopoverTrigger>
        <PopoverContent align="start" className="w-80 space-y-3 p-3">
          <div className="space-y-0.5">
            <p className="text-xs text-muted-foreground">
              {`${employeeTitle(employee)} · ${shortDate(date)} ${L(WEEKDAY_KEYS[dayOfWeek(date)])}`}
            </p>
            <p className="text-sm">{L("App::Roster:Now", what)}</p>
            <p className="text-xs text-muted-foreground">{why}</p>
          </div>
          <DayEditor
            cell={cell}
            shifts={props.shiftList}
            ranks={props.ranks}
            busy={props.busy}
            onSetShift={(shiftId) => props.onSetShift(employeeId, date, shiftId)}
            onSetRest={(paid) => props.onSetRest(employeeId, date, paid)}
            onClearOverride={props.onClearOverride}
          />
        </PopoverContent>
      </Popover>
    </td>
  );
}

/** 某天全视图都放的假：任何一格是法定节假日或公司假日就在表头标出来。 */
function holidayOf(props: RosterGridProps, date: string): number | null {
  for (const employee of props.employees) {
    const kind = props.index.get(employee.id ?? "")?.get(date)?.kind;
    if (kind === DAY_KIND.PublicHoliday || kind === DAY_KIND.CompanyHoliday) return kind;
  }
  return null;
}

/** 排班是「员工 × 日期」的网格，不是列表，故不走 data-table 块，手写一张紧凑表格。 */
export function RosterGrid(props: RosterGridProps) {
  const L = useLocalization();

  return (
    <div className="overflow-x-auto rounded-lg border bg-card">
      <table className="w-full border-separate border-spacing-0 text-sm">
        <thead>
          <tr>
            <th className="sticky left-0 z-10 min-w-36 border-r border-b bg-card px-4 py-2 text-left font-medium">
              {L("App::Roster:Employee")}
            </th>
            {props.dates.map((date, i) => {
              const holiday = holidayOf(props, date);
              const today = date === props.today;
              return (
                <th
                  key={date}
                  className={cn(
                    "min-w-16 border-b px-1 py-2 text-center font-medium",
                    isWeekend(date) && "bg-muted",
                    i === 7 && "border-l-2",
                  )}
                >
                  <div className={cn("tabular-nums", today && "font-semibold text-primary")}>{shortDate(date)}</div>
                  <div className={cn("text-xs font-normal text-muted-foreground", today && "text-primary")}>
                    {today ? L("App::Roster:Today") : L(WEEKDAY_KEYS[dayOfWeek(date)])}
                  </div>
                  {holiday !== null && (
                    <div className="text-xs font-normal text-status-warning">
                      {L(holiday === DAY_KIND.PublicHoliday ? "App::DayKind:PublicHoliday" : "App::DayKind:CompanyHoliday")}
                    </div>
                  )}
                </th>
              );
            })}
          </tr>
        </thead>
        <tbody>
          {props.employees.map((employee) => {
            const row = props.index.get(employee.id ?? "");
            return (
              <tr key={employee.id}>
                <td className="sticky left-0 z-10 h-px border-r border-b bg-card p-0">
                  {/* 人名是单人纵向视图的入口：网格擅长多人横向对比，看清一个人的两周要换成竖排。
                      td 的 h-px 让按钮的 h-full 能撑到整行高度，整格都可点。
                      焦点用内描边而非 ring：全局把 ring 压成 10% 光晕（前提是另有实边框），这里没有边框 */}
                  <button
                    type="button"
                    className="flex size-full min-h-11 cursor-pointer flex-col justify-center px-4 py-1.5 text-left hover:bg-accent focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring"
                    onClick={() => props.onOpenEmployee(employee)}
                  >
                    <div className="font-medium">{employeeTitle(employee)}</div>
                    {employee.name && employee.employeeNo && (
                      <div className="text-xs text-muted-foreground tabular-nums">{employee.employeeNo}</div>
                    )}
                  </button>
                </td>
                {props.dates.map((date, i) => (
                  <RosterCellButton
                    key={date}
                    {...props}
                    employee={employee}
                    date={date}
                    cell={row?.get(date) ?? EMPTY_CELL}
                    weekStart={i === 7}
                  />
                ))}
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

/** 图例：先列本视图用到的班次（颜色、全名、排了几天），再列其余几种格子与角标。 */
export function RosterLegend(props: {
  inView: { shiftId: string; days: number }[];
  shifts: Map<string, RosterShift>;
}) {
  const L = useLocalization();
  const chip = "inline-flex h-5 items-center rounded px-1.5 text-xs";
  return (
    <div className="space-y-2 text-sm">
      {props.inView.length > 0 && (
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <span className="text-xs text-muted-foreground">{L("App::Roster:ShiftsInView")}</span>
          {props.inView.map((item) => (
            <span key={item.shiftId} className="inline-flex items-center gap-1.5">
              <ShiftChip shift={props.shifts.get(item.shiftId)} className="h-5 min-w-0 text-xs" />
              {props.shifts.get(item.shiftId)?.name ?? "—"}
              <span className="text-xs text-muted-foreground">{L("App::Roster:Days", item.days)}</span>
            </span>
          ))}
        </div>
      )}
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2 text-muted-foreground">
        <span className="text-xs">{L("App::Roster:LegendOther")}</span>
        <span className="inline-flex items-center gap-1.5">
          <span className={chip}>{L("App::Roster:Rest")}</span>
          {L("App::DayKind:RestDay")}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span className={cn(chip, "bg-status-success/15 text-status-success")}>{L("App::Roster:Chip:PaidRest")}</span>
          {L("App::DayKind:PaidRestDay")}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span className={cn(chip, "bg-status-warning/15 text-status-warning")}>{L("App::Roster:Chip:Holiday")}</span>
          {L("App::Roster:Holiday")}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span className={cn(chip, "border border-dashed border-muted-foreground")}>{L("App::Roster:Chip:Pending")}</span>
          {L("App::Roster:PendingLegend")}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span aria-hidden className="size-1.5 rounded-full bg-primary" />
          {L("App::Roster:Source:Override")}
        </span>
        <span className="inline-flex items-center gap-1.5">
          <span aria-hidden className="size-1.5 rounded-full border border-muted-foreground" />
          {L("App::Roster:MatchedLegend")}
        </span>
      </div>
    </div>
  );
}
