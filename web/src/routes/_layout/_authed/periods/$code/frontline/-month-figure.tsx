import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { JcStackAttendanceSettlementFrontlineWorkbenchPersonDto as WorkbenchPerson } from "@/api/models";
import { cn } from "@/lib/utils";
import { type GapTotal, monthOdd } from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";

/** 月合计一格：一位小数的小时；不一样的一方标橙，两方比时系统下面写多少。 */
export function MonthFigure(props: { value: number | null | undefined; odd?: boolean; delta?: number }) {
  const L = useLocalization();
  if (props.value == null) return <span className="text-muted-foreground">—</span>;
  return (
    <div className="whitespace-nowrap tabular-nums">
      <span className={cn("font-medium", props.odd && "rounded bg-status-warning/15 px-1 font-semibold text-status-warning")}>{props.value.toFixed(1)}</span>
      {props.delta ? (
        <p className="text-[11px] text-muted-foreground">
          {L(props.delta > 0 ? "App::FrontlineSummary:More" : "App::FrontlineSummary:Less", Math.abs(props.delta).toFixed(1))}
        </p>
      ) : null}
    </div>
  );
}

export function twoWay(system: number | undefined, clerk: number | null | undefined) {
  const odd = monthOdd({ system, clerk });
  return { odd, delta: odd ? Math.round(((system ?? 0) - (clerk ?? 0)) * 10) / 10 : undefined };
}

/** 人员行差异徽标下面的一行：某一方多多少、少多少小时；没差的不写。 */
export function GapLine(props: { source: "system" | "request" | "clerk"; gap: GapTotal }) {
  const L = useLocalization();
  const { more, less } = props.gap;
  if (more === 0 && less === 0) return null;
  const parts = [
    more > 0 ? L("App::FrontlineSummary:More", more.toFixed(1)) : null,
    less > 0 ? L("App::FrontlineSummary:Less", less.toFixed(1)) : null,
  ].filter(Boolean);
  return (
    <p className="mt-0.5 text-xs font-semibold whitespace-nowrap text-status-warning tabular-nums">
      {L(MONTH_SOURCE_KEYS[props.source])} {parts.join(L("App::FrontlineSummary:GapSeparator"))}
    </p>
  );
}

export const MONTH_SOURCE_KEYS = {
  system: "App::OvertimeThreeWay:SourceSystem",
  request: "App::OvertimeThreeWay:SourceRequest",
  clerk: "App::OvertimeThreeWay:SourceClerk",
} as const;

/** 加班月合计三方；没有申请单时申请记 0（与系统、文员照样比），没有文员表时文员不参与比。 */
export function overtimeMonth(row: WorkbenchPerson) {
  return { system: row.overtimeSystem ?? 0, request: row.overtimeRequested ?? 0, clerk: row.overtimeClerk };
}
