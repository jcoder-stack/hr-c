import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import { createContext, useContext } from "react";
import type { JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as DayDto } from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { AttendancePermissions } from "@/permissions";
import {
  clockText,
  dayKindKey,
  duration,
  ISSUE_KEYS,
  issueTone,
  spanText,
} from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { dayOfWeek, WEEKDAY_KEYS } from "@/routes/_layout/_authed/periods/$code/-overtime-review";

/** 从周期工作台跳来时链接里带的周期号；列定义在模块级，单元格从这里取。 */
export const MachinePeriodContext = createContext<string | undefined>(undefined);

export function useMachinePeriod(): string | undefined {
  return useContext(MachinePeriodContext);
}

/** 姓名带企微账号。带了周期号且能看周期时点进该周期的个人页；BP 看不到考勤，只是文本。 */
export function MachineEmployeeLink(props: {
  employeeId: string | undefined;
  name: string | null | undefined;
  account: string | null | undefined;
  period?: string;
}) {
  const can = usePermissionChecker();
  const account = props.account ? <span className="text-muted-foreground">（{props.account}）</span> : null;
  if (!props.employeeId || !props.period || !can(AttendancePermissions.Periods.Default)) {
    return (
      <span>
        {props.name}
        {account}
      </span>
    );
  }
  return (
    <Link
      to="/periods/$code/employees/$employeeId"
      params={{ code: props.period, employeeId: props.employeeId }}
      className="rounded-sm underline-offset-4 hover:underline focus-visible:ring-2 focus-visible:ring-ring"
    >
      {props.name}
      {account}
    </Link>
  );
}

/** 看不到起算规则页签的人（BP）只看到提示，没有跳转按钮。 */
export function NoRulesAlert(props: { onOpenRules?: () => void }) {
  const L = useLocalization();
  return (
    <Alert>
      <AlertDescription className="flex flex-wrap items-center gap-3">
        <span>{L("App::OvertimeMachine:NoRulesHint")}</span>
        {props.onOpenRules ? (
          <Button type="button" size="sm" variant="outline" onClick={props.onOpenRules}>
            {L("App::OvertimeMachine:RulesTab")}
          </Button>
        ) : null}
      </AlertDescription>
    </Alert>
  );
}

/** 逐日明细：统计页展开一个人、个人页的加班打卡记录共用。 */
export function MachineDayTable({ days }: { days: DayDto[] }) {
  const L = useLocalization();
  return (
    // 主题把单元格上下内边距清零，行高由表格自己给；刷卡多时会折行，上下也要留白
    <Table className="[&_td]:h-11 [&_td]:py-2! [&_:is(th,td):not(:first-child)]:px-3!">
      <TableHeader>
        <TableRow>
          <TableHead>{L("App::DayDate")}</TableHead>
          <TableHead>{L("App::OvertimeMachine:Weekday")}</TableHead>
          <TableHead>{L("App::OvertimeMachine:DayKind")}</TableHead>
          <TableHead>{L("App::SummaryAttendanceGroup")}</TableHead>
          <TableHead>{L("App::OvertimeMachine:Punches")}</TableHead>
          <TableHead>{L("App::OvertimeMachine:StartTime")}</TableHead>
          <TableHead>{L("App::OvertimeMachine:Span")}</TableHead>
          <TableHead className="text-right">{L("App::OvertimeMachine:Valid1")}</TableHead>
          <TableHead className="text-right">{L("App::OvertimeMachine:Valid2")}</TableHead>
          <TableHead>{L("App::OvertimeMachine:Issue")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {days.map((day) => (
          <DayRow key={day.date} day={day} />
        ))}
      </TableBody>
    </Table>
  );
}

function DayRow({ day }: { day: DayDto }) {
  const L = useLocalization();
  const date = day.date ?? "";
  const nextDay = L("App::NextDay");
  const kind = dayKindKey(day);
  const issue = day.issue ?? 0;
  const issueKey = ISSUE_KEYS[issue];
  return (
    <TableRow>
      <TableCell className="tabular-nums">{date}</TableCell>
      <TableCell>{L(WEEKDAY_KEYS[dayOfWeek(date)])}</TableCell>
      <TableCell>{kind ? L(kind) : "—"}</TableCell>
      <TableCell>{day.attendanceGroupName || "—"}</TableCell>
      <TableCell className="min-w-36 whitespace-normal tabular-nums">
        {(day.punches ?? []).map((punch) => clockText(punch, date, nextDay)).join(L("App::ListSeparator"))}
      </TableCell>
      {/* 非工作日从首卡算起，没有起算时刻 */}
      <TableCell className="tabular-nums">
        {day.ruleStartTime ? clockText(day.ruleStartTime, date, nextDay) : "—"}
      </TableCell>
      <TableCell className="tabular-nums">
        {day.startTime && day.endTime ? spanText(day.startTime, day.endTime, date, nextDay) : "—"}
        {day.lunchMinutes ? (
          <span className="ml-2 text-xs text-muted-foreground">
            {L(
              "App::OvertimeMachine:LunchDeducted",
              duration(day.lunchMinutes, { hour: L("App::UnitHour"), minute: L("App::UnitMinute") }),
            )}
          </span>
        ) : null}
      </TableCell>
      <TableCell className="text-right tabular-nums">
        {duration(day.thresholdMinutes ?? 0, { hour: L("App::UnitHour"), minute: L("App::UnitMinute") })}
      </TableCell>
      <TableCell className="text-right tabular-nums">
        {duration(day.minutes ?? 0, { hour: L("App::UnitHour"), minute: L("App::UnitMinute") })}
      </TableCell>
      <TableCell>
        {issueKey ? <StatusBadge status={issueTone(issue)}>{L(issueKey)}</StatusBadge> : null}
      </TableCell>
    </TableRow>
  );
}
