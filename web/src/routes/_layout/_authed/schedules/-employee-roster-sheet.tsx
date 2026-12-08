import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useState } from "react";
import type { JcStackAttendanceScheduleRosterEmployeeDto } from "@/api/models";
import { isPendingNote } from "@/components/attendance/shift-match";
import { dayOfWeek } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { cn } from "@/lib/utils";
import { DAY_KIND, employeeSummary, type RosterCell } from "@/routes/_layout/_authed/schedules/-roster";
import {
  cellMatchNote,
  type DayActions,
  EMPTY_CELL,
  isWeekend,
  shortDate,
  WEEKDAY_KEYS,
} from "@/routes/_layout/_authed/schedules/-roster-grid";
import {
  CellMarker,
  DayChip,
  DayEditor,
  describeCell,
  type ShiftRanks,
  shiftTimes,
} from "@/routes/_layout/_authed/schedules/-roster-parts";
import type { RosterShift } from "@/routes/_layout/_authed/schedules/-roster-shift";

/**
 * 一个人的排班，按周竖着看。
 *
 * 网格是为多人横向对比做的，看一个人时格子只放得下上班时刻；竖过来一天一行，班次全名、时段、
 * 来源（人改过的带原因）各有位置，「改这天」在行内展开，不再挤进弹层。
 *
 * 用抽屉不用路由：窗口起止与部门都是页面的组件 state，不在 URL 里。跳路由再回来会重置成
 * 「今天起两周」，HR 翻到第三周点个人就被弹回来。
 */
export function EmployeeRosterSheet(
  props: DayActions & {
    employee: JcStackAttendanceScheduleRosterEmployeeDto | undefined;
    dates: string[];
    row: Map<string, RosterCell> | undefined;
    shifts: Map<string, RosterShift>;
    shiftList: RosterShift[];
    ranks: ShiftRanks;
    today: string;
    canEdit: boolean;
    onClose: () => void;
  },
) {
  const L = useLocalization();
  const { employee } = props;
  const [openDay, setOpenDay] = useState<string | null>(null);
  const summary = employeeSummary(props.row, props.dates, props.today);
  const weeks = [props.dates.slice(0, 7), props.dates.slice(7, 14)].filter((week) => week.length > 0);
  // 改完一天就收起，免得下一次点开的是上一个人或上一天的编辑区
  const done = <T extends unknown[]>(fn: (...args: T) => void) => (...args: T) => {
    fn(...args);
    setOpenDay(null);
  };

  return (
    <Sheet
      open={employee !== undefined}
      onOpenChange={(open) => {
        if (!open) {
          setOpenDay(null);
          props.onClose();
        }
      }}
    >
      <SheetContent className="w-full sm:max-w-xl">
        {employee && (
          <>
            <SheetHeader>
              <SheetTitle>{employee.name || employee.employeeNo}</SheetTitle>
              <SheetDescription>
                {[
                  employee.name ? employee.employeeNo : null,
                  employee.departmentName,
                  `${props.dates[0]} ~ ${props.dates.at(-1)}`,
                ]
                  .filter(Boolean)
                  .join(" · ")}
              </SheetDescription>
            </SheetHeader>
            <div className="space-y-4 overflow-y-auto px-4 pb-6">
              <div className="grid grid-cols-2 overflow-hidden rounded-lg border sm:grid-cols-4">
                {(
                  [
                    ["work", "App::Roster:SummaryWork", false],
                    ["rest", "App::Roster:SummaryRest", false],
                    ["override", "App::Roster:SummaryOverride", false],
                    ["pending", "App::Roster:SummaryPending", summary.pending > 0],
                  ] as const
                ).map(([key, label, warn]) => (
                  <div key={key} className="border-r border-b px-4 py-3 last:border-r-0 sm:border-b-0">
                    <div className="text-xs text-muted-foreground">{L(label)}</div>
                    <div className={cn("text-xl font-semibold tabular-nums", warn && "text-status-warning")}>
                      {L("App::Roster:Days", summary[key])}
                    </div>
                  </div>
                ))}
              </div>

              {weeks.map((week) => (
                <section key={week[0]} className="overflow-hidden rounded-lg border">
                  <header className="flex justify-between border-b bg-muted/50 px-4 py-2 text-xs text-muted-foreground">
                    <span className="tabular-nums">{`${shortDate(week[0])} ~ ${shortDate(week.at(-1) ?? week[0])}`}</span>
                    <span>{L("App::Roster:WeekWork", employeeSummary(props.row, week, props.today).work)}</span>
                  </header>
                  <ul className="divide-y">
                    {week.map((date) => {
                      const cell = props.row?.get(date) ?? EMPTY_CELL;
                      const note = cellMatchNote(cell, date, props.today);
                      const shift = cell.shiftId ? props.shifts.get(cell.shiftId) : undefined;
                      const { what, why } = describeCell(L, cell, note, shift);
                      const open = openDay === date;
                      const isToday = date === props.today;
                      return (
                        <li
                          key={date}
                          className={cn(
                            "grid grid-cols-[3.5rem_4.5rem_minmax(0,1fr)_auto] items-center gap-3 px-4 py-2.5",
                            isWeekend(date) && "bg-muted/40",
                            isToday && "shadow-[inset_3px_0_0_var(--color-primary)]",
                          )}
                        >
                          <div className="tabular-nums">
                            <div className="font-medium">{shortDate(date)}</div>
                            <div className={cn("text-xs text-muted-foreground", isToday && "text-primary")}>
                              {isToday ? L("App::Roster:Today") : L(WEEKDAY_KEYS[dayOfWeek(date)])}
                            </div>
                          </div>
                          <span className="relative inline-flex">
                            <DayChip
                              cell={cell}
                              note={note}
                              shift={shift}
                              className="min-w-16"
                            />
                            <CellMarker cell={cell} note={note} className="absolute -top-0.5 -right-0.5" />
                          </span>
                          <div className="min-w-0">
                            <div className="truncate font-medium">{what}</div>
                            <div className="text-xs text-muted-foreground">
                              {shift && cell.kind === DAY_KIND.ScheduledWorkday && !isPendingNote(note) ? `${shiftTimes(L, shift)} · ${why}` : why}
                            </div>
                          </div>
                          {props.canEdit && !cell.inactive ? (
                            <Button
                              type="button"
                              variant={open ? "secondary" : "ghost"}
                              size="sm"
                              aria-expanded={open}
                              onClick={() => setOpenDay(open ? null : date)}
                            >
                              {L(open ? "App::Roster:Collapse" : "App::Roster:EditDay")}
                            </Button>
                          ) : (
                            <span />
                          )}
                          {open && (
                            <div className="col-span-full rounded-md border bg-card p-3">
                              <DayEditor
                                cell={cell}
                                shifts={props.shiftList}
                                ranks={props.ranks}
                                busy={props.busy}
                                onSetShift={done((shiftId: string) =>
                                  props.onSetShift(employee.id ?? "", date, shiftId),
                                )}
                                onSetRest={done((paid?: boolean) => props.onSetRest(employee.id ?? "", date, paid))}
                                onClearOverride={done(props.onClearOverride)}
                              />
                            </div>
                          )}
                        </li>
                      );
                    })}
                  </ul>
                </section>
              ))}
            </div>
          </>
        )}
      </SheetContent>
    </Sheet>
  );
}
