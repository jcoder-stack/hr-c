import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useGetApiAttendanceOvertimeMachineEmployeesEmployeeId } from "@/api/endpoints/overtime-machine/overtime-machine";
import type { JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as MachineDayDto } from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useDurationFormat } from "@/components/attendance/time-format";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { type MachineDuration, type MachineFigures, machineDayText, machineIssueDates } from "@/routes/_layout/_authed/periods/-day-calendar";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";
import { MachineDayTable } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-parts";
import { clockText, hasPunches, ISSUE_KEYS, issueTone } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";

/** 个人页打开时才查，区间就是周期起止；与统计页同一个生成的 hook，失效刷新沿用 `refreshOvertimeMachine`。 */
/** `allowed` 是调用方查过的 FlexibleHours 权限；没有它时不发请求。 */
export function useEmployeeOvertimeMachine(
  employeeId: string,
  from: string | undefined,
  to: string | undefined,
  allowed: boolean,
) {
  return useGetApiAttendanceOvertimeMachineEmployeesEmployeeId(
    employeeId,
    { from, to },
    { query: { enabled: allowed && Boolean(from && to) } },
  );
}

export type EmployeeOvertimeMachine = ReturnType<typeof useEmployeeOvertimeMachine>;

const VALID_KEYS = {
  valid1: "App::OvertimeMachine:Valid1",
  valid2: "App::OvertimeMachine:Valid2",
} as const;

/** 「加班打卡」一格的注脚：周一至周五与周六日各多少、几天，写法同月报加班那一格。 */
export function MachineSplit(props: { figures: MachineDuration }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const { figures } = props;
  return (
    <>
      <span className="block">
        {L("App::SummaryMonToFri")} {formatDuration(figures.weekdayMinutes)} · {figures.weekdayDays}{" "}
        {L("App::UnitDays")}
      </span>
      <span className="block">
        {L("App::SummaryWeekendOvertime")} {formatDuration(figures.weekendMinutes)} · {figures.weekendDays}{" "}
        {L("App::UnitDays")}
      </span>
    </>
  );
}

/**
 * 概况里那一格说不了的事：查询失败、没算出加班的天与原因。
 * `figures` 只在概况没有出格子时传（人工核算的人、没有汇总的人），数字由这里写，不会两处都有。
 */
export function OvertimeMachineCard(props: { query: EmployeeOvertimeMachine; figures: MachineFigures | null }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const { query, figures } = props;
  const issues = machineIssueDates(query.data?.days ?? []);
  if (!query.isError && issues.length === 0 && figures === null) return null;
  return (
    <Card className="gap-2 py-4">
      <CardHeader className="px-4">
        <CardDescription>{L("App::OvertimeMachine:Title")}</CardDescription>
      </CardHeader>
      <CardContent className="space-y-2 px-4 text-sm">
        {query.isError ? (
          <LoadFailed
            text={L("App::OvertimeMachine:LoadFailed")}
            busy={query.isFetching}
            onRetry={() => void query.refetch()}
          />
        ) : (
          <>
            {figures ? (
              <div className="flex flex-wrap gap-x-8 gap-y-2">
                {(["valid1", "valid2"] as const).map((key) => (
                  <div key={key} className="space-y-1">
                    <p className="text-xs text-muted-foreground">{L(VALID_KEYS[key])}</p>
                    <p className="text-2xl tabular-nums">{formatDuration(figures[key].totalMinutes)}</p>
                    <p className="text-xs text-muted-foreground tabular-nums">
                      <MachineSplit figures={figures[key]} />
                    </p>
                  </div>
                ))}
              </div>
            ) : null}
            {issues.length > 0 ? (
              <ul className="space-y-1.5">
                {issues.map(({ issue, dates }) => (
                  <li key={issue} className="flex flex-wrap items-baseline gap-x-2 gap-y-1">
                    <StatusBadge status={issueTone(issue)}>{L(ISSUE_KEYS[issue])}</StatusBadge>
                    <span className="text-muted-foreground tabular-nums">
                      {dates.length} {L("App::UnitDays")} ·{" "}
                      {dates.map((date) => date.slice(5)).join(L("App::ListSeparator"))}
                    </span>
                  </li>
                ))}
              </ul>
            ) : null}
          </>
        )}
      </CardContent>
    </Card>
  );
}

/** 当日详情里的一块：起止与时长（或没算出来的原因，含没有规则），再列当天归属的全部卡。 */
export function OvertimeMachineDayBlock(props: { day: MachineDayDto }) {
  const L = useLocalization();
  const { day } = props;
  if (!hasPunches(day)) return null;
  // 格子与浮层不提没有规则的天，这里列了卡就要说明为什么没有时长
  const issueKey = ISSUE_KEYS[day.issue ?? 0];
  const text = machineDayText(day, L) ?? (issueKey ? L("App::OvertimeMachine:CellLine", L(issueKey)) : null);
  const date = day.date ?? "";
  const nextDay = L("App::NextDay");
  const punches = (day.punches ?? []).map((punch) => clockText(punch, date, nextDay));
  return (
    <div className="space-y-1 rounded-lg border border-border px-3.5 py-3 text-sm">
      {text ? <p>{text}</p> : null}
      <p className="text-muted-foreground tabular-nums">
        {L("App::OvertimeMachine:Punches")} {punches.join(L("App::ListSeparator"))}
      </p>
    </div>
  );
}

/** 个人页的「加班打卡记录」：只列有卡的天，含有异常与没有规则的天。 */
export function OvertimeMachineRecords(props: { query: EmployeeOvertimeMachine }) {
  const L = useLocalization();
  const { query } = props;
  if (query.isError) {
    return (
      <LoadFailed
        text={L("App::OvertimeMachine:DaysLoadFailed")}
        busy={query.isFetching}
        onRetry={() => void query.refetch()}
      />
    );
  }
  if (query.isPending) return <Skeleton className="h-40 rounded-xl" />;
  const days = (query.data.days ?? []).filter(hasPunches);
  if (days.length === 0) {
    return <p className="text-sm text-muted-foreground">{L("App::OvertimeMachine:RecordsEmpty")}</p>;
  }
  return (
    <div className="overflow-hidden rounded-xl border bg-card">
      <MachineDayTable days={days} />
    </div>
  );
}
