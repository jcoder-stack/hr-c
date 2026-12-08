import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { Check } from "lucide-react";
import { Fragment, type ReactNode, useMemo, useState } from "react";
import type {
  JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as MachineDayDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  CALENDAR_WEEKDAY_KEYS,
  CalendarGrid,
  CalendarSwatch,
  DayCell as CalendarDayCell,
} from "@/components/attendance/calendar-grid";
import {
  CORRECTED_METRICS,
  dayReviewState,
  rawIfDiffers,
} from "@/components/attendance/corrections";
import { missingPunchSegments } from "@/components/attendance/missing-punch";
import { useDurationFormat, useHoursFormat, useMetricFormat } from "@/components/attendance/time-format";
import { Toggle } from "@/components/ui/toggle";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { DAY_KIND_KEYS, ISSUE_FLAG, issueFlagKeys } from "@/routes/_layout/_authed/periods/-employee-days";
import {
  type DayFocus,
  type DaySeverity,
  daySeverity,
  isRestMachineOvertime,
  type MachineBadge,
  machineBadge,
  machineDayText,
  machinePunchesText,
  matchesDayFocus,
  SEVERITY_TONE,
} from "@/routes/_layout/_authed/periods/-day-calendar";
import { compactDuration } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { timeOfDay } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { PunchDayCell, spanText } from "@/routes/_layout/_authed/periods/$code/-punch-day-cell";
import {
  LegendButton,
  type PunchLegendKey,
  punchDimmed,
  punchLegendItems,
  punchLegendKeys,
} from "@/routes/_layout/_authed/periods/$code/-punch-legend";
import {
  dayShiftOf,
  type DayShift,
  scheduleDiff,
} from "@/routes/_layout/_authed/periods/$code/-punch-shifts";

type FormatDuration = (minutes: number | null | undefined) => string;

/** 后端的告警码：自由打卡班上按时刻跨天的请假，首日或末日只占当天一部分。 */
const CROSS_DAY_LEAVE_WARNING = "FreeShiftCrossDayLeave";

const SEVERITIES: DaySeverity[] =["issue", "warning", "leave", "ok", "rest", "pending"];

const SEVERITY_LABEL_KEYS: Record<DaySeverity, string> = {
  issue: "App::DaySeverity:Issue",
  warning: "App::DaySeverity:Warning",
  leave: "App::DaySeverity:Leave",
  ok: "App::DaySeverity:Ok",
  rest: "App::DaySeverity:Rest",
  pending: "App::DaySeverity:Pending",
};

/** 与 StatusBadge 同一套 status-* token，日历格、图例、徽章三处配色不会走偏。 */
const TONE_FILL: Record<Status, string> = {
  success: "bg-status-success/15 text-status-success",
  info: "bg-status-info/15 text-status-info",
  warning: "bg-status-warning/15 text-status-warning",
  error: "bg-status-error/15 text-status-error",
  neutral: "bg-status-neutral/15 text-status-neutral",
};

/** 休息日加班：底色仍是休息的 muted，用信息色的边框与文字标出来，不和请假的信息色实底混在一起。 */
const REST_OVERTIME_FILL = "border-status-info/50 bg-muted text-status-info";

/** 休息日退到 muted、未核算只留虚线边框：这两类不是「状态」，不该和异常争夺注意力。 */
function severityFill(severity: DaySeverity): string {
  if (severity === "rest") return "bg-muted text-muted-foreground";
  // 基类给的是透明边框，虚线要自己带上颜色才画得出来
  if (severity === "pending") return "border-border border-dashed text-muted-foreground";
  return TONE_FILL[SEVERITY_TONE[severity]];
}

/** 时长行的取值与配色：tone 用的是格子与徽章同一套 status-* token，三处不会各配一版色。 */
type DurationRow = [
  key: string,
  pick: (day: DayDto) => number | null | undefined,
  tone: string,
];

const TOOLTIP_ROWS: DurationRow[] = [
  ["App::DayWorkMinutes", (day) => day.totalWorkMinutes, "text-foreground"],
  ["App::DayLateMinutes", (day) => day.lateMinutes, "text-status-warning"],
  ["App::DayEarlyLeaveMinutes", (day) => day.earlyLeaveMinutes, "text-status-warning"],
  ["App::DayAbsentMinutes", (day) => day.absentMinutes, "text-status-error"],
  ["App::DayLeaveMinutes", (day) => day.leaveMinutes, "text-status-info"],
  ["App::DayOvertimeMinutes", (day) => day.overtimeMinutes, "text-status-info"],
];

function MetricDot(props: { tone: string }) {
  return (
    <span aria-hidden className={cn("size-1.5 shrink-0 rounded-full bg-current", props.tone)} />
  );
}

/** 一天的「首进 / 末出」：第一段的进、最后一段的出；一端没打卡用破折号占位。
 *  两端都没有则返回 null——那是缺卡日，由异常标签来说明。 */
function punchSpan(day: DayDto): string | null {
  // 按段序取首末，不依赖后端返回顺序
  const segments = [...(day.segments ?? [])].sort((a, b) => (a.index ?? 0) - (b.index ?? 0));
  if (segments.length === 0) return null;
  const checkIn = timeOfDay(segments[0].checkInLocal);
  const checkOut = timeOfDay(segments[segments.length - 1].checkOutLocal);
  if (!checkIn && !checkOut) return null;
  return `${checkIn || "—"}–${checkOut || "—"}`;
}

/** 迟到超过容忍会被按步长转成旷工，`lateMinutes` 归零而 `absentMinutes` 冒出来；
 *  单看「旷工」会以为人整天没来，所以有打卡时补一句来源说明。 */
function isAbsentFromLate(day: DayDto): boolean {
  return (day.lateMinutes ?? 0) === 0 && (day.absentMinutes ?? 0) > 0 && punchSpan(day) !== null;
}

/** 异常日的一行结论：按「旷工 → 缺卡 → 迟到 → 早退」取最重的一项，迟到与旷工带上时长。 */
function issueSummary(day: DayDto, L: (key: string) => string, format: FormatDuration): string {
  const flags = day.issueFlags ?? 0;
  // 班次不符时其余判罚都挂起了，格子只说这一件事
  if (flags & ISSUE_FLAG.ShiftMismatch) return L("App::DayShiftMismatch");
  if (flags & ISSUE_FLAG.Absent) {
    // 旷工分钟为空时只写「旷工」，免得渲染成「旷工 —」
    return (day.absentMinutes ?? 0) > 0 ? `${L("App::IssueFlag:Absent")} ${format(day.absentMinutes)}` : L("App::IssueFlag:Absent");
  }
  if (flags & ISSUE_FLAG.MissingCheckIn) return L("App::IssueFlag:MissingCheckIn");
  if (flags & ISSUE_FLAG.MissingCheckOut) return L("App::IssueFlag:MissingCheckOut");
  if ((day.lateMinutes ?? 0) > 0) return `${L("App::IssueFlag:Late")} ${format(day.lateMinutes)}`;
  if ((day.earlyLeaveMinutes ?? 0) > 0) {
    return `${L("App::IssueFlag:EarlyLeave")} ${format(day.earlyLeaveMinutes)}`;
  }
  const keys = issueFlagKeys(flags);
  return keys.length > 0 ? L(keys[0]) : "";
}

const ABSENCE_ROWS: [key: string, pick: (day: DayDto) => number | null | undefined][] = [
  ["App::DayLeaveMinutes", (day) => day.leaveMinutes],
  ["App::DayOutingMinutes", (day) => day.outingMinutes],
  ["App::DayBusinessTripMinutes", (day) => day.businessTripMinutes],
];

/** 请假 / 外出 / 出差可以同一天并存，格子只放得下一行，取时长最大的那项。 */
function absenceSummary(day: DayDto, L: (key: string) => string, format: FormatDuration): string {
  const top = ABSENCE_ROWS.map(([key, pick]) => [key, pick(day) ?? 0] as const).sort(
    (a, b) => b[1] - a[1],
  )[0];
  return top[1] > 0 ? `${L(top[0])} ${format(top[1])}` : "";
}

/** 格子写的是「这天的结论」而不是「这天的配置」：班次名每天都一样，写在格子里等于没写，
 *  改由汇总卡承担。格内两行文案在 mcp/hrc_mcp/days.py（cell_summary / cell_detail）里有同样一份，改这里要同步改那边。 */
function cellSummary(
  day: DayDto,
  L: (key: string) => string,
  format: FormatDuration,
  formatHours: FormatDuration,
): string {
  switch (daySeverity(day)) {
    case "rest": {
      // 写出是哪种休息：法定假日、调休与周末同色，不写字就只能靠颜色猜，浅色的休息底又和假勤底很像
      const key = day.kind === undefined ? undefined : DAY_KIND_KEYS[day.kind];
      return key ? L(key) : "";
    }
    case "pending":
      return L("App::DayUncalculated");
    case "issue":
    case "warning":
      return issueSummary(day, L, format);
    case "leave":
      return absenceSummary(day, L, formatHours);
    default:
      // 豁免掉判定的天既没有异常也没有卡，摘要会空成一格白：退回说出结论本身
      return punchSpan(day) ?? L(SEVERITY_LABEL_KEYS.ok);
  }
}

/** 有生效纠正的天，格子右下角给一个「已纠正」角标，并把原算值划线摆在旁边：
 *  HR 一眼要能分出「这天本来什么样」与「现在算成什么样」。 */
function correctedRawLabel(
  day: DayDto,
  L: (key: string) => string,
  format: FormatDuration,
): string | null {
  for (const metric of CORRECTED_METRICS) {
    const raw = rawIfDiffers(metric.effective(day), metric.raw(day));
    // 带上指标名：光一个划掉的「8 小时」看不出原来判的是旷工还是工时
    if (raw !== null) return `${L(metric.key)} ${format(raw)}`;
  }
  return null;
}

/** 缺卡日不显示首末卡拼的区间：四段班中间缺一张时那个区间照样完整，看着像正常上了一整天。 */
function missingPunchLine(day: DayDto, L: Localize): string {
  const missing = missingPunchSegments(day);
  if (missing.length === 0) return "";
  if (missing.length > 1 || (missing[0].missingCheckIn && missing[0].missingCheckOut)) {
    const cards = missing.reduce(
      (n, s) => n + (s.missingCheckIn ? 1 : 0) + (s.missingCheckOut ? 1 : 0),
      0,
    );
    return L("App::DayMissingPunchCount", cards);
  }
  const only = missing[0];
  return L(
    "App::DayMissingPunchOnSegment",
    only.position,
    L(only.missingCheckIn ? "App::IssueFlag:MissingCheckIn" : "App::IssueFlag:MissingCheckOut"),
  );
}

/** 旷工这一行结论下面补一句来源：迟到折算来的旷工与整天没来是两回事，格子里就要分清。 */
function issueReason(day: DayDto, L: (key: string) => string): string {
  if (isAbsentFromLate(day)) return L("App::DayAbsentFromLate");
  // 整天没打卡与「上了半天班」都记旷工，格子里要分得出来，HR 才知道该找人还是查卡
  const noPunch = (day.segments ?? []).every((seg) => !seg.checkInLocal && !seg.checkOutLocal);
  if (((day.issueFlags ?? 0) & ISSUE_FLAG.Absent) !== 0 && noPunch) return L("App::DayAbsentNoPunch");
  return "";
}

/** 休息日且按实际打卡标了日或夜，返回上班时段；否则 null。 */
function restWorkedSpan(severity: DaySeverity, shift: DayShift | undefined): string | null {
  if (severity !== "rest" || !shift?.label) return null;
  return spanText(shift);
}

const DAY_KIND_REST_DAY = 1;

/** 休息日算出了加班：主行直接写「周日加班 8 小时」，不再只挂一个「有打卡」。
 *  普通休息日写星期几，法定假日、调休等写日子类别，HR 关心的是哪种休息日来加的班。 */
function restOvertimeLabel(
  day: DayDto,
  severity: DaySeverity,
  L: Localize,
  formatHours: FormatDuration,
): string | null {
  if (!isRestOvertime(day, severity)) return null;
  return L("App::DayRestOvertime", restDayName(day, L), formatHours(day.overtimeMinutes));
}

function restDayName(day: DayDto, L: Localize): string {
  const kindKey = day.kind === undefined ? undefined : DAY_KIND_KEYS[day.kind];
  return day.kind === DAY_KIND_REST_DAY || !kindKey ? L(weekdayKey(day.date ?? "")) : L(kindKey);
}

/** 加班机上的休息日加班：主行另起名字，不与月报的「周日加班」混为一谈。 */
function restMachineLabel(
  day: DayDto,
  severity: DaySeverity,
  machine: MachineDayDto | undefined,
  L: Localize,
): string | null {
  if (!isRestMachineOvertime(machine, severity)) return null;
  return L("App::OvertimeMachine:RestOvertime", restDayName(day, L), compactDuration(machine?.minutes ?? 0));
}

function isRestOvertime(day: DayDto, severity: DaySeverity): boolean {
  return severity === "rest" && (day.overtimeMinutes ?? 0) > 0;
}

function weekdayKey(date: string): string {
  const sundayFirst = new Date(`${date}T00:00:00`).getDay();
  return CALENDAR_WEEKDAY_KEYS[(sundayFirst + 6) % 7];
}

/** 工作日的加班挂在右上角：主行留给打卡时段与考勤结论，加班是附带的一件事。 */
function overtimeBadge(day: DayDto, severity: DaySeverity, L: Localize): string | null {
  const minutes = day.overtimeMinutes ?? 0;
  if (severity === "rest" || minutes <= 0) return null;
  return L("App::DayOvertimeBadge", String(Math.round(minutes / 6) / 10));
}

/** 缺卡但工时照算的天，工时与缺几张卡写在同一行：只写缺卡会被读成这天没算工时。 */
function missingPunchWithWork(day: DayDto, L: Localize, formatHours: FormatDuration): string {
  const line = missingPunchLine(day, L);
  if (!line || (day.totalWorkMinutes ?? 0) <= 0) return line;
  return `${L("App::DayWorkMinutes")} ${formatHours(day.totalWorkMinutes)} · ${line}`;
}

/** 「没排班有打卡」的天：待处理与已核对各一种角标，按排班异常的判定，不看打卡配对。 */
type OffScheduleMark = "pending" | "reviewed" | null;

function offScheduleMark(day: DayDto, show: boolean): OffScheduleMark {
  if (!show || !day.offSchedule) return null;
  return day.offSchedule.review ? "reviewed" : "pending";
}

function MachineMark({ mark }: { mark: MachineBadge }) {
  return (
    <span
      className={cn(
        "max-w-full truncate rounded-full border bg-background px-1 text-xs leading-5 tabular-nums",
        mark.tone === "warning"
          ? "border-status-warning text-status-warning"
          : "border-status-info border-dashed text-status-info",
      )}
    >
      {mark.text}
    </span>
  );
}

/** 周期内没有日结果的日子：仍占位，否则整月会错位。当天有加班卡时列出卡，格子点不开，原因放悬停与读屏。 */
function EmptyDayCell(props: { date: string; tall: boolean; machine?: MachineDayDto; showMark: boolean }) {
  const L = useLocalization();
  const mark = props.showMark ? machineBadge(props.machine, L) : null;
  const punches = machinePunchesText(props.machine, L);
  const full = [props.machine ? machineDayText(props.machine, L) : null, punches].filter(Boolean).join(" ");
  return (
    <div
      role={full ? "group" : undefined}
      aria-label={full ? `${props.date} ${full}` : undefined}
      title={full || undefined}
      className={cn(
        props.tall ? "min-h-20" : "h-20",
        "rounded-md border border-dashed p-2 text-sm text-muted-foreground tabular-nums",
        full && "flex flex-wrap content-start items-center justify-between gap-1",
      )}
    >
      {props.date.slice(8, 10)}
      {mark ? <MachineMark mark={mark} /> : null}
      {punches ? <span className="w-full text-xs break-words text-status-info">{punches}</span> : null}
    </div>
  );
}

function DayCell(props: {
  day: DayDto;
  shift?: DayShift;
  dimmed: boolean;
  selectedDate?: string;
  onSelect: (day: DayDto) => void;
  offSchedule: OffScheduleMark;
  /** 点亮「没排班有打卡」时这天可勾选：undefined 表示不可选，布尔值是选没选。 */
  picked?: boolean;
  /** 这天的加班打卡（个人页传入）；没传时格子与原来完全一致。 */
  machine?: MachineDayDto;
  /** 这个日历带加班打卡数据：所有格子一起等高伸展。 */
  tall?: boolean;
}) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const formatHours = useHoursFormat();
  const formatMetric = useMetricFormat();
  const { day } = props;
  const date = day.date ?? "";
  const severity = daySeverity(day);
  const span = punchSpan(day);
  const restOvertime = restOvertimeLabel(day, severity, L, formatHours);
  // 两份都有时主行写月报那份，加班打卡由角标说，两个数都看得见
  const restMachine = restMachineLabel(day, severity, props.machine, L);
  const label = restOvertime ?? restMachine ?? cellSummary(day, L, formatDuration, formatHours);
  const badge = overtimeBadge(day, severity, L);
  const reason = issueReason(day, L);
  // 跨日纠正（如整月补假单）会覆盖到周末，休息日本来就没有结论可纠正，标了只是噪音
  const reviewState = severity === "rest" ? "none" : dayReviewState(day);
  const corrected = reviewState === "corrected";
  const confirmed = reviewState === "confirmed";
  const rawLabel = corrected ? correctedRawLabel(day, L, formatDuration) : null;
  // 班次不符的天判罚挂起，按排班原算的结果放进浮层，HR 看得到「本来要判什么」
  const rawBySchedule =
    ((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) !== 0 ? correctedRawLabel(day, L, formatDuration) : null;
  // 入职、离职当天豁免处理相同，只是名称不同；两者同天时只摆一个角标
  const exemptKey = day.hireDayExempt ? "App::DayHireDayExempt" : day.leaveDayExempt ? "App::DayLeaveDayExempt" : null;
  // 自由打卡班的跨天请假：当天请假时长是封顶值，等 HR 人工核对；纠正之后角标仍留着，说明这天为什么被改过
  const crossDayLeave = (day.warnings ?? []).includes(CROSS_DAY_LEAVE_WARNING);
  // 休息日确实来上了班：写出实际上班时段，底色与严重度不变，休息日是否算加班不在这里判
  const restWorked = restWorkedSpan(severity, props.shift);
  const secondary =
    restWorked ??
    (restOvertime !== null ? span : undefined) ??
    (reason || missingPunchWithWork(day, L, formatHours) || (span !== null && span !== label ? span : undefined));
  const machineMark = machineBadge(props.machine, L);
  const machineFull = props.machine ? machineDayText(props.machine, L) : null;
  const machinePunches = machinePunchesText(props.machine, L);
  const tooltip = () => (
    <div className="space-y-1">
      <div className="tabular-nums">{date}</div>
      {span === null ? null : (
        <div className="tabular-nums">
          {L("App::DayPunchSpan")} {span}
        </div>
      )}
      {day.calculated ? null : (
        <div className="flex items-center gap-1.5 text-muted-foreground">
          <MetricDot tone="text-muted-foreground" />
          {L("App::DayUncalculated")}
        </div>
      )}
      {TOOLTIP_ROWS.filter(([, pick], index) => index === 0 || (pick(day) ?? 0) > 0).map(
        ([key, pick, tone]) => (
          <Fragment key={key}>
            <div className={cn("flex items-center gap-1.5 tabular-nums", tone)}>
              <MetricDot tone={tone} />
              {L(key)} {formatMetric(key, pick(day))}
            </div>
            {key === "App::DayAbsentMinutes" && isAbsentFromLate(day) ? (
              <div className="pl-3 text-xs text-muted-foreground">
                {L("App::DayAbsentFromLate")}
              </div>
            ) : null}
          </Fragment>
        ),
      )}
      {machineFull ? <div className="text-status-info tabular-nums">{machineFull}</div> : null}
      {machinePunches ? <div className="text-status-info tabular-nums">{machinePunches}</div> : null}
      {rawBySchedule ? (
        <div className="text-muted-foreground">{L("App::DayRawBySchedule", rawBySchedule)}</div>
      ) : null}
      {corrected ? <div className="text-muted-foreground">{L("App::DayCorrected")}</div> : null}
      {confirmed ? <div className="text-muted-foreground">{L("App::DayConfirmed")}</div> : null}
      {exemptKey !== null ? <div className="text-muted-foreground">{L(exemptKey)}</div> : null}
      {day.weComNoRecord ? <div className="text-status-info">{L("App::WeComNoRecord:Mark")}</div> : null}
      {crossDayLeave ? (
        <div className="text-status-warning">
          {L(`App::CalcWarning:${CROSS_DAY_LEAVE_WARNING}`)}
        </div>
      ) : null}
    </div>
  );

  // 排班异常的角标优先：它是要 HR 处理的事；其余休息日有打卡的角标照旧，休息日加班整格已换色写明，不再挂角标
  const topBadge =
    props.offSchedule !== null ? (
      <StatusBadge status={props.offSchedule === "pending" ? "warning" : "neutral"} className="px-1.5 py-0 text-xs">
        {L(props.offSchedule === "pending" ? "App::OffScheduleMark:Pending" : "App::OffScheduleDay:Reviewed")}
      </StatusBadge>
    ) : restWorked !== null && restOvertime === null ? (
      <StatusBadge status="neutral" className="px-1.5 py-0 text-xs">
        {L("App::DayRestWorked")}
      </StatusBadge>
    ) : day.weComNoRecord ? (
      <StatusBadge status="info" className="px-1.5 py-0 text-xs">
        {/* 窄格子写全会盖住日期、伸到旁边的格子，只留圆点；读屏由格子的 aria-label 说 */}
        <span className="hidden lg:inline">{L("App::WeComNoRecord:Mark")}</span>
      </StatusBadge>
    ) : null;
  // 有加班打卡角标的天，其余角标也进日期那一行排队、放不下就换行；没有的天照旧悬在右上角，格子不变
  const floatingTop =
    topBadge !== null && machineMark === null ? <span className="absolute top-2 right-2">{topBadge}</span> : null;
  const overtimeMark =
    badge === null ? null : (
      // 不用带圆点的 StatusBadge，窄屏格子只有八九十像素
      <span className="shrink-0 rounded-full border border-status-info/40 bg-background px-1 text-xs leading-5 whitespace-nowrap text-status-info tabular-nums">
        {badge}
      </span>
    );
  const hasBottom = corrected || confirmed || exemptKey !== null || crossDayLeave;
  const pickBox =
    props.picked === undefined ? null : (
      <span
        aria-hidden
        className={cn(
          "absolute right-2 bottom-1.5 flex size-4 items-center justify-center rounded-sm border",
          props.picked ? "border-primary bg-primary text-primary-foreground" : "border-border bg-background",
        )}
      >
        {props.picked ? <Check width={12} height={12} /> : null}
      </span>
    );

  return (
    <CalendarDayCell
      date={date}
      // aria-label 会盖掉按钮内容，结论与打卡时段要一并读出来
      ariaLabel={[
        date,
        L(SEVERITY_LABEL_KEYS[severity]),
        label,
        span !== label ? span : null,
        machineFull,
        machinePunches,
        corrected ? L("App::DayCorrected") : null,
        confirmed ? L("App::DayConfirmed") : null,
        exemptKey !== null ? L(exemptKey) : null,
        crossDayLeave ? L("App::DayCrossDayLeave") : null,
        props.offSchedule === "pending" ? L("App::OffScheduleMark:Pending") : null,
        props.offSchedule === "reviewed" ? L("App::OffScheduleDay:Reviewed") : null,
        day.weComNoRecord ? L("App::WeComNoRecord:Mark") : null,
        props.picked === undefined ? null : L(props.picked ? "App::OffSchedulePick:Picked" : "App::OffSchedulePick:NotPicked"),
      ]
        .filter(Boolean)
        .join(" ")}
      label={label || undefined}
      secondary={secondary}
      tall={props.tall}
      extra={machinePunches ?? undefined}
      reserveBottom={(machineMark !== null || machinePunches !== null) && (hasBottom || pickBox !== null)}
      // 旷工来源跟着结论一起变红：灰字会让人以为那只是备注，而不是这天判红的原因。
      // 继承格子自己的语义色而不是另配一支红，两种红并排时会显得是两件事
      secondaryClassName={reason && severity === "issue" ? "opacity-80" : undefined}
      selected={props.selectedDate === date}
      className={props.dimmed && props.selectedDate !== date ? "opacity-20" : undefined}
      fill={restOvertime !== null || restMachine !== null ? REST_OVERTIME_FILL : severityFill(severity)}
      // 右上角有角标（休息日有打卡、加班）时圆点让位；休息日加班整格已换色，圆点也不再提供信息
      dotClassName={restOvertime !== null || topBadge !== null ? undefined : severityFill(severity)}
      // 加班放在日期同一行
      corner={
        machineMark === null ? (
          (overtimeMark ?? undefined)
        ) : (
          <span className="ml-auto flex max-w-full min-w-0 flex-wrap justify-end gap-1">
            {overtimeMark}
            {topBadge}
            <MachineMark mark={machineMark} />
          </span>
        )
      }
      onClick={() => props.onSelect(day)}
      tooltip={tooltip}
      // 角标收在格子的左右内边距之间：窄屏上格子只有五十来像素，不夹住会把原算值甩到日历外面
      // 入职 / 离职日豁免靠左、已纠正靠右：两者极少同天出现，分两侧摆也不会互相挤占
      overlay={
        floatingTop !== null || hasBottom || pickBox !== null ? (
          <>
            {floatingTop}
            {pickBox}
            {hasBottom && pickBox === null ? (
            <span className="absolute inset-x-2 bottom-1 flex items-center justify-between gap-1">
              {crossDayLeave ? (
                <StatusBadge status="warning" className="shrink-0 px-1.5 py-0 text-xs">
                  {L("App::DayCrossDayLeave")}
                </StatusBadge>
              ) : exemptKey !== null ? (
                <StatusBadge status="info" className="shrink-0 px-1.5 py-0 text-xs">
                  {L(exemptKey)}
                </StatusBadge>
              ) : (
                <span />
              )}
              {corrected ? (
                <span className="flex min-w-0 items-center gap-1">
                  {rawLabel === null ? null : (
                    <span className="min-w-0 truncate text-xs text-muted-foreground line-through tabular-nums">
                      {rawLabel}
                    </span>
                  )}
                  <StatusBadge status="success" className="shrink-0 px-1.5 py-0 text-xs">
                    {L("App::DayCorrected")}
                  </StatusBadge>
                </span>
              ) : null}
              {confirmed ? (
                <StatusBadge status="info" className="shrink-0 px-1.5 py-0 text-xs">
                  {L("App::DayConfirmed")}
                </StatusBadge>
              ) : null}
            </span>
            ) : null}
          </>
        ) : undefined
      }
    />
  );
}

type Lens = "overview" | "punches";

/** 图例项：综合视角是严重度加「休息日加班」「休息日加班卡」「休息日有打卡」，打卡视角见 `-punch-legend`。 */
type LegendKey = DaySeverity | "restWorked" | "restOvertime" | "restMachine" | "offSchedule" | PunchLegendKey;

export function DayCalendarView(props: {
  days: DayDto[];
  dateFrom: string;
  dateTo: string;
  /** 当日详情抽屉开着的那一天，格子加选中框 */
  selectedDate?: string;
  /** 点一天打开当日详情抽屉；抽屉的状态由页面持有，日历与表格两个视图共用同一个。 */
  onSelect: (day: DayDto) => void;
  /** 汇总卡上点中的那一项：有它时固定在综合视角，只留命中的天，图例筛选让位。 */
  focus?: DayFocus | null;
  /** 在日历这边动了视角或图例，就不再是「汇总卡点的那一项」了。 */
  onClearFocus?: () => void;
  /** 有打卡查看权限时才标「没排班有打卡」，与排班异常页同一判定。 */
  showOffSchedule?: boolean;
  /** 点亮「没排班有打卡」时：待处理的天点一下是勾选或取消，不打开当日详情。 */
  picking?: { picked: ReadonlySet<string>; onToggle: (day: DayDto) => void };
  /** 日历下方、图例之前的一行，点亮后的选择条放在这里。 */
  footer?: ReactNode;
  /** 按日期索引的加班打卡，两个视角都列卡，角标只在综合视角；不传时日历不变。 */
  machineDays?: ReadonlyMap<string, MachineDayDto>;
}) {
  const L = useLocalization();
  const { days, dateFrom, dateTo, selectedDate, onSelect } = props;
  const byDate = useMemo(() => new Map(days.map((day) => [day.date ?? "", day])), [days]);
  const shifts = useMemo(() => new Map(days.map((day) => [day.date ?? "", dayShiftOf(day)])), [days]);
  const focus = props.focus ?? null;
  const [ownLens, setLens] = useState<Lens>("overview");
  const lens: Lens = focus ? "overview" : ownLens;
  const [compare, setCompare] = useState(false);
  const [filter, setFilter] = useState<ReadonlySet<LegendKey>>(new Set());

  const switchLens = (next: Lens) => {
    props.onClearFocus?.();
    setLens(next);
    setFilter(new Set());
  };
  const switchCompare = (next: boolean) => {
    setCompare(next);
    if (!next) setFilter((current) => new Set([...current].filter((key) => key !== "diff")));
  };
  const toggle = (key: LegendKey) => {
    props.onClearFocus?.();
    setFilter((current) => {
      const next = new Set(current);
      if (!next.delete(key)) next.add(key);
      return next;
    });
  };
  const filteredOut = (keys: LegendKey[]) =>
    filter.size > 0 && !keys.some((key) => filter.has(key));

  // 带加班打卡时格子里多一行卡、角标也会换行，两个视角的格子都一起等高伸展
  const tall = props.machineDays !== undefined && props.machineDays.size > 0;

  const renderDay = (date: string) => {
    const day = byDate.get(date);
    if (!day) {
      return (
        <EmptyDayCell
          date={date}
          tall={tall}
          machine={props.machineDays?.get(date)}
          showMark={lens === "overview"}
        />
      );
    }
    const shift = shifts.get(date);
    if (lens === "overview") {
      const severity = daySeverity(day);
      const keys: LegendKey[] = [severity];
      if (isRestOvertime(day, severity)) keys.push("restOvertime");
      else if (restWorkedSpan(severity, shift) !== null) keys.push("restWorked");
      if (isRestMachineOvertime(props.machineDays?.get(date), severity)) keys.push("restMachine");
      const mark = offScheduleMark(day, props.showOffSchedule ?? false);
      if (mark === "pending") keys.push("offSchedule");
      const pickable = props.picking !== undefined && mark === "pending";
      return (
        <DayCell
          day={day}
          shift={shift}
          dimmed={focus ? !matchesDayFocus(day, focus) : filteredOut(keys)}
          selectedDate={selectedDate}
          onSelect={pickable ? props.picking!.onToggle : onSelect}
          offSchedule={mark}
          picked={pickable ? props.picking!.picked.has(date) : undefined}
          machine={props.machineDays?.get(date)}
          tall={tall}
        />
      );
    }
    const actual = shift ?? { label: null, span: null, unpaired: [] };
    const diff = compare ? scheduleDiff(day, actual) : null;
    return (
      <PunchDayCell
        day={day}
        shift={actual}
        compare={compare}
        diff={diff}
        dimmed={punchDimmed(filter, punchLegendKeys(actual, diff), compare, diff)}
        selectedDate={selectedDate}
        onSelect={onSelect}
        machine={props.machineDays?.get(date)}
        tall={tall}
      />
    );
  };

  // 综合视角的图例只列本月出现过的类别并带天数：八项全摆时多数是这个人这个月没有的，天数顺带回答「各有几天」
  const overviewCounts = useMemo(() => {
    const counts = new Map<LegendKey, number>();
    const add = (key: LegendKey) => counts.set(key, (counts.get(key) ?? 0) + 1);
    for (const day of days) {
      const severity = daySeverity(day);
      add(severity);
      if (isRestOvertime(day, severity)) add("restOvertime");
      else if (restWorkedSpan(severity, shifts.get(day.date ?? "")) !== null) add("restWorked");
      if (isRestMachineOvertime(props.machineDays?.get(day.date ?? ""), severity)) add("restMachine");
      if (offScheduleMark(day, props.showOffSchedule ?? false) === "pending") add("offSchedule");
    }
    return counts;
  }, [days, shifts, props.showOffSchedule, props.machineDays]);

  const overviewLegend: [LegendKey, ReactNode, string][] = [
          ...SEVERITIES.map(
            (severity) =>
              [
                severity,
                <CalendarSwatch key={severity} className={severityFill(severity)} />,
                L(SEVERITY_LABEL_KEYS[severity]),
              ] as [LegendKey, ReactNode, string],
          ),
          [
            "restOvertime",
            <CalendarSwatch key="restOvertime" className={REST_OVERTIME_FILL} />,
            L("App::DayRestOvertimeLegend"),
          ],
          [
            "restMachine",
            <CalendarSwatch key="restMachine" className={cn(REST_OVERTIME_FILL, "border-dashed")} />,
            L("App::OvertimeMachine:RestOvertimeLegend"),
          ],
          [
            "restWorked",
            <CalendarSwatch key="restWorked" className="bg-status-neutral/15" />,
            L("App::DayRestWorked"),
          ],
          [
            "offSchedule",
            <CalendarSwatch key="offSchedule" className="border-status-warning bg-background" />,
            L("App::OffScheduleMark:Pending"),
          ],
        ];
  const legend: [LegendKey, ReactNode, string][] =
    lens === "overview"
      ? overviewLegend
          .filter(([key]) => (overviewCounts.get(key) ?? 0) > 0)
          .map(([key, swatch, label]) => [key, swatch, `${label} ${overviewCounts.get(key)}`])
      : punchLegendItems(L, compare);

  return (
    <div className="space-y-3 rounded-xl border bg-card p-4">
      <div className="flex flex-wrap items-center gap-3">
        <ToggleGroup
          type="single"
          variant="outline"
          size="sm"
          value={lens}
          // Radix 在再次点击当前项时发空串，那不是一个视角，忽略掉
          onValueChange={(value) => {
            if (value === "overview" || value === "punches") switchLens(value);
          }}
        >
          <ToggleGroupItem value="overview">{L("App::DayCalendarLens:Overview")}</ToggleGroupItem>
          <ToggleGroupItem value="punches">{L("App::DayCalendarLens:Punches")}</ToggleGroupItem>
        </ToggleGroup>
        {lens === "punches" ? (
          <Toggle variant="outline" size="sm" pressed={compare} onPressedChange={switchCompare}>
            {L("App::ScheduleCompare")}
          </Toggle>
        ) : null}
      </div>

      <CalendarGrid
        weekdayKeys={CALENDAR_WEEKDAY_KEYS}
        from={dateFrom}
        to={dateTo}
        renderDay={renderDay}
      />

      {props.footer}

      <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
        {legend.map(([key, swatch, label]) => (
          <LegendButton
            key={key}
            active={!focus && filter.has(key)}
            onToggle={() => toggle(key)}
            swatch={swatch}
            label={label}
          />
        ))}
        {filter.size > 0 || focus ? (
          <button
            type="button"
            onClick={() => {
              props.onClearFocus?.();
              setFilter(new Set());
            }}
            className="px-2 py-0.5 underline-offset-4 hover:underline"
          >
            {L("App::ClearFilter")}
          </button>
        ) : null}
      </div>
    </div>
  );
}
