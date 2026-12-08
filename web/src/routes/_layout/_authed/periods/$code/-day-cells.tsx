import { useLocalization } from "@jcoder-stack/abp-react/react";
import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementPeriodDaySegmentDto as SegmentDto,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { AssignmentSourceBadge } from "@/components/attendance/entity-cells";
import { hasExpectedWindow } from "@/components/attendance/corrections";
import { useDurationFormat, useHoursFormat } from "@/components/attendance/time-format";
import { CALCULATED_REASON_KEYS } from "@/routes/_layout/_authed/periods/-employee-days";
import { compareDayGroups } from "@/routes/_layout/_authed/periods/$code/-group-comparison";

export const WEEKDAY_KEYS = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"].map(
  (name) => `App::Weekday:${name}`,
);

/** 后端 `*Local` 是不带时区的本地墙钟时间（"2026-08-03T08:30:00"），按字符串截出 HH:mm 直接显示：
 *  交给 `Date` 解析会按浏览器时区再换算一次，把 08:30 显示成别的钟点。 */
export const timeOfDay = (value: string | null | undefined) => (value ? value.slice(11, 16) : "");

/** 缺卡显示破折号而不是留空：空白会让人以为这一段没排班，而不是人没打卡。
 *  时段取应到应走而非班次名义区间：弹性班的名义区间是 [最早可到, 最晚该走] 的外包络，
 *  跟当日详情抽屉显示的不是一个东西，同一天两处不一致只会让人以为算错了。 */
export function SegmentLine(props: { segment: SegmentDto }) {
  const L = useLocalization();
  const { segment } = props;
  return (
    <div className="whitespace-nowrap tabular-nums">
      <span>
        {hasExpectedWindow(segment)
          ? `${timeOfDay(segment.expectedStartLocal)}–${timeOfDay(segment.expectedEndLocal)}`
          : L("App::DayNoAttendanceRequired")}
      </span>
      <span className="ml-2 text-muted-foreground">
        {L("App::PunchType:CheckIn")} {timeOfDay(segment.checkInLocal) || "—"} /{" "}
        {L("App::PunchType:CheckOut")} {timeOfDay(segment.checkOutLocal) || "—"}
      </span>
    </div>
  );
}

/** 只有真核算过的那一天给徽章，其余四种原因是「还没算」的状态说明，用 muted 文字，
 *  免得整月未到期的日子铺满一列徽章。 */
export function CalculatedCell(props: { day: DayDto }) {
  const L = useLocalization();
  const reason = props.day.calculatedReason ?? 0;
  const key = CALCULATED_REASON_KEYS[reason];
  const text = key ? L(key) : String(reason);
  if (props.day.calculated) return <StatusBadge status="success">{text}</StatusBadge>;
  return <span className="text-muted-foreground">{text}</span>;
}

/** 警告是后端的告警码（NoShift 等），命中不了词条就退回显示原码；申请串是后端拼好的
 *  「类型 分钟」摘要，本身不是词条。 */
export function NotesCell(props: { day: DayDto }) {
  const L = useLocalization();
  const { warnings, requests } = props.day;
  if (!warnings?.length && !requests?.length) return null;
  return (
    <div className="space-y-0.5 text-xs text-muted-foreground">
      {warnings?.map((code) => {
        const key = `App::CalcWarning:${code}`;
        const text = L(key);
        return <div key={code}>{text === key ? code : text}</div>;
      })}
      {requests?.map((item) => (
        <div key={item}>{item}</div>
      ))}
    </div>
  );
}

/** 只出数字，右对齐与等宽由列的 `meta.align` 给——单元格外壳归 data-table 所有。 */
export function MinutesCell(props: { minutes: number | null | undefined }) {
  const formatDuration = useDurationFormat();
  return <>{formatDuration(props.minutes)}</>;
}

/** 请假、外出、出差时长：按小时带小数。 */
export function HoursCell(props: { minutes: number | null | undefined }) {
  const formatHours = useHoursFormat();
  return <>{formatHours(props.minutes)}</>;
}

/** 考勤组对照：企微规则、花名册、系统分配三方各占一行，缺的一方显示破折号；
 *  花名册未匹配时显示原文，方便照着原文去改配置而不是去猜企微写的是哪个组。 */
export function GroupsCell(props: { day: DayDto }) {
  const L = useLocalization();
  const comparison = compareDayGroups(props.day);
  const rosterText = comparison.roster
    ? "unmatched" in comparison.roster
      ? comparison.roster.raw
        ? L("App::DayGroupsUnmatchedWithRaw", comparison.roster.raw)
        : L("App::DayGroupsUnmatched")
      : comparison.roster.name
    : "—";
  return (
    <div className="space-y-0.5 text-xs">
      <div>
        {L("App::DayGroupsWeComPrefix")}
        {comparison.wecom?.name ?? "—"}
        {comparison.wecom?.unknown ? (
          <span className="text-muted-foreground">{L("App::DayGroupsUnknownRuleSuffix")}</span>
        ) : null}
      </div>
      <div>
        {L("App::DayGroupsRosterPrefix")}
        {rosterText}
      </div>
      <div className="flex items-center gap-1.5">
        {L("App::DayGroupsAssignedPrefix")}
        {comparison.assigned?.name ?? "—"}
        {comparison.assigned?.source != null ? (
          <AssignmentSourceBadge source={comparison.assigned.source} />
        ) : null}
      </div>
      {comparison.mismatch ? (
        <StatusBadge status="warning">{L("App::DayGroupsMismatch")}</StatusBadge>
      ) : null}
    </div>
  );
}

/** 逐日页三张表都是客户端数据、一页出完，内建页脚的页码与「每页行数」点了不动，
 *  只留一个总数——它同时是搜索过滤掉多少行的回执。 */
export function RowCountFooter(props: { count: number }) {
  const L = useLocalization();
  return (
    <span className="text-sm tabular-nums text-muted-foreground">
      {L("Table:Total", props.count)}
    </span>
  );
}
