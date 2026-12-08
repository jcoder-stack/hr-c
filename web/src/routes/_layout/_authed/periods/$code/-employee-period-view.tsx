import { PermissionGuard, useAppConfig, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import { Download, Maximize2, Minimize2, TriangleAlert } from "lucide-react";
import { Fragment, type ReactNode, useCallback, useMemo, useState } from "react";
import { useGetApiAttendancePeriodsCodeSetupIssues } from "@/api/endpoints/period/period";
import { useGetApiAttendancePeriodsCodeEmployeesEmployeeId } from "@/api/endpoints/period-summary/period-summary";
import type {
  JcStackAttendanceDirectoryEmploymentDto as EmploymentDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementEmployeePeriodSummaryDto as SummaryDto,
  JcStackAttendanceSettlementEmployeeReportFiguresDto as ReportFiguresDto,
  JcStackAttendanceSettlementSetupIssueDto as SetupIssueDto,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { activeCorrections } from "@/components/attendance/corrections";
import { canConfirmDay, pendingReviewCount } from "@/components/attendance/confirm-review";
import { leaveBreakdown } from "@/components/attendance/leave-breakdown";
import { exportUrl } from "@/components/attendance/download";
import { isManualSettlement, isPresumedPresent } from "@/components/attendance/settlement-mode";
import { formatDays } from "@/components/attendance/time";
import { useDurationFormat, useHoursFormat } from "@/components/attendance/time-format";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
import { Sheet, SheetContent, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Skeleton } from "@/components/ui/skeleton";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import {
  EMPLOYEE_STATUS_KEYS,
  ISSUE_FLAG,
  lastPunchDate,
  trailingAbsenceRun,
} from "@/routes/_layout/_authed/periods/-employee-days";
import { errorCodeLocalizationKey, LEAVE_TO_CONFIRM, SETUP_ISSUE_TYPE_KEYS } from "@/routes/_layout/_authed/periods/-setup-issues";
import { formatSpan, periodEmploymentDates } from "@/routes/_layout/_authed/employees/-employments";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { type DayFocus, type MachineFigures, machineFigures } from "@/routes/_layout/_authed/periods/-day-calendar";
import {
  MachineSplit,
  OvertimeMachineCard,
  OvertimeMachineDayBlock,
  OvertimeMachineRecords,
  useEmployeeOvertimeMachine,
} from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-employee";
import { hasPunches } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { DayCalendarView } from "@/routes/_layout/_authed/periods/$code/-day-calendar-view";
import { DayCorrectionsView } from "@/routes/_layout/_authed/periods/$code/-day-corrections-view";
import { DayWeComRecordsView } from "@/routes/_layout/_authed/periods/$code/-day-wecom-records-view";
import {
  DayRequestsView,
  monthRequests,
  pendingRequestCount,
  REQUEST_STATUS_PENDING,
} from "@/routes/_layout/_authed/periods/$code/-day-requests-view";
import { DayTableView } from "@/routes/_layout/_authed/periods/$code/-day-table-view";
import { periodShowsOvertime } from "@/routes/_layout/_authed/periods/$code/-overtime";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import { ReviewSheet } from "@/routes/_layout/_authed/periods/$code/-review-sheet";
import {
  isOffSchedulePending,
  useScheduleAnomalyActions,
} from "@/routes/_layout/_authed/periods/$code/-schedule-anomaly-actions";
import { TerminateDialog } from "@/routes/_layout/_authed/periods/$code/-terminate-dialog";
import { WeComSyncButton } from "@/routes/_layout/_authed/periods/$code/-wecom-sync-button";
import { noRecordSpans, spanText } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";

/** 整月的申请去重：跨日的单子会在每一天各出现一次，按 id 收一遍。 */
function shiftNames(days: DayDto[]): string {
  const counts = new Map<string, number>();
  for (const day of days) {
    if (day.shiftName) counts.set(day.shiftName, (counts.get(day.shiftName) ?? 0) + 1);
  }
  return [...counts.entries()]
    .sort((a, b) => b[1] - a[1])
    .slice(0, 2)
    .map(([name]) => name)
    .join(" / ");
}

/** 汇总卡里的一格：标签、一个数、一行口径。HR 要找的「这个月旷了几天、还剩几天没复核」各占一格横排。
 *  `attention` 是「等你处理」，整格铺提醒底色；`muted` 是为 0 的数，退成灰字不抢眼。 */
function StatCell(props: {
  label: string;
  value: ReactNode;
  tone?: "danger" | "attention" | "muted";
  note?: ReactNode;
  wide?: boolean;
}) {
  return (
    // 提醒底色是半透明的，直接铺在格子上会透出容器那层充当分隔线的底色而发灰，所以先垫一层卡片色
    <div className={cn("min-w-0 bg-card", props.wide ? "flex-[1.4_1_10rem]" : "flex-[1_1_7.5rem]")}>
      <div className={cn("h-full space-y-1 p-4", props.tone === "attention" ? "bg-status-warning/10" : undefined)}>
        <p className="text-sm text-muted-foreground">{props.label}</p>
        <div
          className={cn(
            "text-2xl tabular-nums",
            props.tone === "danger" ? "text-destructive" : undefined,
            props.tone === "muted" ? "text-muted-foreground" : undefined,
          )}
        >
          {props.value}
        </div>
        {props.note ? <div className="text-xs text-muted-foreground tabular-nums">{props.note}</div> : null}
      </div>
    </div>
  );
}

/** 待复核里缺卡但工时照算的天：卡片上写明工时已算，免得把「待复核」读成这几天没算工时。 */
function pendingMissingPunchWithWork(days: DayDto[]): { days: number; minutes: number } {
  const missing = ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut;
  const hits = days.filter(
    (day) => canConfirmDay(day) && ((day.issueFlags ?? 0) & missing) !== 0 && (day.totalWorkMinutes ?? 0) > 0,
  );
  return { days: hits.length, minutes: hits.reduce((sum, day) => sum + (day.totalWorkMinutes ?? 0), 0) };
}

/** 加班天数按日期的星期几分，与汇总里周一至五、周六、周日三份加班分钟的口径一致。 */
function overtimeDayCounts(days: DayDto[]): { weekday: number; weekend: number } {
  let weekday = 0;
  let weekend = 0;
  for (const day of days) {
    if ((day.overtimeMinutes ?? 0) <= 0 || !day.date) continue;
    const dow = new Date(`${day.date}T00:00:00`).getDay();
    if (dow === 0 || dow === 6) weekend++;
    else weekday++;
  }
  return { weekday, weekend };
}

const PAY_TYPE_MONTHLY = 0;

/** 汇总没带表口径的数字时（旧缓存、人工核算之外的异常情况）按月薪表的取法从汇总里算，不含迟到早退折算。 */
function fallbackReportFigures(s: SummaryDto): ReportFiguresDto {
  const total = s.totalAttendanceDays ?? 0;
  return {
    sheet: PAY_TYPE_MONTHLY,
    scheduledDays: s.scheduledDays ?? 0,
    actualDays: s.actualWorkDays ?? 0,
    totalDays: total,
    absenceDays: (s.scheduledDays ?? 0) - total,
    penaltyDays: 0,
  };
}

function formatPercent(ratio: number): string {
  return `${Math.round(ratio * 1000) / 10}%`;
}

/** 出勤数的小表：列是月报里的那几栏，行是口径（一线两行，月薪一行不带行名）；末列是缺勤，大于 0 用错误色。 */
function ReportTable(props: {
  columns: string[];
  rows: { label?: string; values: string[]; alert?: boolean }[];
}) {
  const labelled = props.rows.some((row) => row.label);
  return (
    <div
      className="grid items-baseline gap-x-4 gap-y-1"
      style={{
        gridTemplateColumns: `${labelled ? "auto " : ""}repeat(${props.columns.length}, minmax(0, 1fr))`,
      }}
    >
      {labelled ? <span /> : null}
      {props.columns.map((column) => (
        <span key={column} className="truncate text-xs text-muted-foreground">
          {column}
        </span>
      ))}
      {props.rows.map((row, index) => (
        <Fragment key={row.label ?? index}>
          {labelled ? <span className="text-sm whitespace-nowrap text-muted-foreground">{row.label}</span> : null}
          {row.values.map((value, i) => (
            <span
              key={props.columns[i]}
              className={cn(
                "text-xl tabular-nums",
                row.alert && i === row.values.length - 1 ? "text-destructive" : undefined,
              )}
            >
              {value}
            </span>
          ))}
        </Fragment>
      ))}
    </div>
  );
}

interface Fact {
  label: string;
  value: string;
  /** 色点的颜色，与日历格同一套 status-* token。 */
  tone?: string;
  /** 能在日历上点出来的那几项才有。 */
  focus?: DayFocus;
}

/** 汇总卡第二行里的一项。带 `focus` 的是按钮：点了日历只留命中的天，再点取消。 */
function FactItem(props: { fact: Fact; active: boolean; onToggle: () => void }) {
  const { fact } = props;
  const body = (
    <>
      <span className="flex items-center gap-1.5 text-xs text-muted-foreground">
        {fact.tone ? <span aria-hidden className={cn("size-2 rounded-full bg-current", fact.tone)} /> : null}
        {fact.label}
      </span>
      <span className="block text-base font-medium tabular-nums">{fact.value}</span>
    </>
  );
  if (fact.focus === undefined) return <div className="px-2 py-1.5">{body}</div>;
  return (
    <button
      type="button"
      aria-pressed={props.active}
      onClick={props.onToggle}
      className={cn(
        "rounded-md border px-2 py-1.5 text-left focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none",
        props.active ? "border-ring bg-accent" : "border-transparent hover:border-border",
      )}
    >
      {body}
    </button>
  );
}

const REQUEST_APPROVED = 0;
const EMPLOYEE_LEFT = 1;
const ABSENCE_HINT_SETTING = "Attendance.Hint.ConsecutiveAbsenceDays";

/** 租户设置里「连续旷工几个工作日就提醒」；没配置即不提醒。 */
function useAbsenceHintDays(): number | null {
  const raw = useAppConfig().setting.values[ABSENCE_HINT_SETTING];
  const days = raw ? Number.parseInt(raw, 10) : Number.NaN;
  return Number.isInteger(days) && days > 0 ? days : null;
}

/**
 * 一句话说清这个月为什么长这样，并把处置放在判断依据旁边。
 *
 * 整月旷工的人，页面把几十个一样的红格子推到 HR 脸上，而唯一能分辨原因的线索（覆盖全月却被
 * 驳回或撤销的假单）藏在另一个页签里，「请假天 0」还强化了「他什么都没申请」的错觉。HR 带来的
 * 问题只有一个：这人是离职了、假单没走通、还是排班排错了——三种处置完全不同。
 *
 * 归因文案只陈述数得出来的事实；在职状态与入离职日期紧跟在后面，HR 才有断定的依据，
 * 而不必跳去员工页翻。
 */
function AttributionLine(props: {
  summary: SummaryDto | undefined;
  employment: EmploymentDto | undefined;
  days: DayDto[];
  employeeId: string;
  periodCode: string;
}) {
  const L = useLocalization();
  const [registering, setRegistering] = useState(false);
  const { employment } = props;

  const punches = props.days.reduce(
    (total, day) => total + (day.punches ?? []).filter((punch) => !punch.voided).length,
    0,
  );
  const requests = monthRequests(props.days);
  const unapproved = requests.filter((request) => request.status !== REQUEST_APPROVED);
  const absentDays = props.summary?.absentDays ?? 0;
  const hintDays = useAbsenceHintDays();
  const run = hintDays === null ? null : trailingAbsenceRun(props.days);
  // 月中离职没登记的人走前照常打卡，零打卡的两句接不住，只能看末尾那段连续旷工
  const trailingRun = run && hintDays !== null && run.workdays >= hintDays ? run : null;

  const text =
    absentDays === 0
      ? ""
      : punches === 0 && requests.length === 0
        ? L("App::DaysWhyNoPunchNoRequest")
        : punches === 0
          ? L("App::DaysWhyNoPunchWithRequests", requests.length, unapproved.length)
          : trailingRun
            ? L("App::DaysWhyTrailingAbsence", trailingRun.from, trailingRun.workdays)
            : unapproved.length > 0 && unapproved.length === requests.length
              ? L("App::DaysWhyAllRequestsUnapproved", requests.length)
              : "";

  // 页面断不出这个人离没离职，也不该装作断得出：它知道的只是「有旷工、且没有离职日期」，
  // 而这正是「登记离职日期」可能成立的全部人群。收窄成「整月零打卡」会把月中离职的人漏掉——
  // 他们走之前照常打卡，只是后面拖着一条旷工尾巴，恰恰是最常见的一种。
  // 按钮点开先看预览，按错了的代价只是取消；已经登记过的只显示日期，不再给按钮。
  const canRegister = absentDays > 0 && Boolean(employment) && !employment?.leaveDate;

  const noRecord = noRecordSpans(props.days);
  const highlighted = text !== "" || noRecord.length > 0;

  if (!highlighted && !employment) return null;
  const statusKey = EMPLOYEE_STATUS_KEYS[employment?.status ?? 0];
  const dates = periodEmploymentDates(employment ?? {});
  return (
    // 有归因的那句话时整块是一条提醒：它回答的是「这个月为什么长这样」，灰字一行会被当成备注跳过去
    <div
      className={cn(
        "space-y-2",
        highlighted ? "rounded-xl border border-status-warning/40 bg-status-warning/10 px-4 py-3" : undefined,
      )}
    >
      {text ? (
        <p className="flex items-start gap-2 text-sm font-medium">
          <TriangleAlert width={16} height={16} className="mt-0.5 shrink-0 text-status-warning" aria-hidden />
          {text}
        </p>
      ) : null}
      {noRecord.map((span) => (
        <p key={span.from} className="flex items-start gap-2 text-sm font-medium">
          <TriangleAlert width={16} height={16} className="mt-0.5 shrink-0 text-status-warning" aria-hidden />
          {L("App::WeComNoRecord:CalendarHint", spanText(span.from, span.to, span.ongoing, (date) => L("App::WeComNoRecord:Since", date)))}
        </p>
      ))}
      {employment ? (
        <div className="flex flex-wrap items-center gap-x-3 gap-y-2 text-sm text-muted-foreground">
          <StatusBadge status={employment.status === EMPLOYEE_LEFT ? "neutral" : "success"}>
            {statusKey ? L(statusKey) : employment.status}
          </StatusBadge>
          {(employment.spans?.length ?? 0) > 1 ? (
            employment.spans!.map((s, i) => (
              <span key={i} className="tabular-nums">
                {formatSpan(s, L("App::EmploymentOngoing"))}
              </span>
            ))
          ) : (
            <>
              <span className="tabular-nums">
                {L("App::EmployeeHireDate")} {dates.hireDate || "—"}
              </span>
              <span className="tabular-nums">
                {L("App::EmployeeLeaveDate")} {dates.leaveDate || "—"}
              </span>
            </>
          )}
          {employment.isLeaveInferred ? (
            <span className="text-muted-foreground">{L("App::LeaveInferred")}</span>
          ) : null}
          {canRegister ? (
            <PermissionGuard policy={AttendancePermissions.Employees.Terminate}>
              <Button
                type="button"
                variant={text ? "default" : "outline"}
                size="sm"
                className={highlighted ? "ml-auto" : undefined}
                onClick={() => setRegistering(true)}
              >
                {L("App::RegisterLeaveDate")}
              </Button>
            </PermissionGuard>
          ) : null}
        </div>
      ) : null}
      {/* 默认值按打开那一刻的最后打卡日播种，关掉再开要重新播种，故不常驻 */}
      {registering ? (
        <TerminateDialog
          open
          onOpenChange={setRegistering}
          employeeId={props.employeeId}
          employeeName={props.summary?.employeeName ?? undefined}
          periodCode={props.periodCode}
          defaultLeaveDate={lastPunchDate(props.days)}
        />
      ) : null}
    </div>
  );
}

function SummaryCard(props: {
  summary: SummaryDto | undefined;
  days: DayDto[];
  employeeId: string;
  periodCode: string;
  /** 本月还在审批中的假勤单张数；有才出卡片。 */
  pendingRequests: number;
  onShowPendingRequests: () => void;
  /** 请假、迟到、早退、缺卡里点中的那一项，日历据此只留命中的天；再点一次取消。 */
  focus: DayFocus | null;
  onFocus: (focus: DayFocus | null) => void;
  /** 待处理的「没排班有打卡」天数；没有打卡查看权限时传 0，这一项不出现。 */
  offSchedulePending: number;
  /** 加班打卡机的合计，与月报加班各算各的；没有加班分钟时不出这一格。 */
  machine: MachineFigures | null;
}) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const formatHours = useHoursFormat();
  const s = props.summary;
  if (!s) return null;
  if (isManualSettlement(s.settlementMode)) {
    return (
      <Card className="gap-2 py-4">
        <CardHeader className="px-4">
          <CardDescription>{L("App::Summaries")}</CardDescription>
        </CardHeader>
        <CardContent className="px-4 text-sm text-muted-foreground">{L("App::SummaryManualSettlement")}</CardContent>
      </Card>
    );
  }
  const pending = pendingReviewCount(props.days);
  const missingWithWork = pendingMissingPunchWithWork(props.days);
  const absentDays = s.absentDays ?? 0;
  const shiftMismatchPendingDays = s.shiftMismatchPendingDays ?? 0;
  const overtimeShown = periodShowsOvertime(s, props.days);
  const overtimeDays = overtimeDayCounts(props.days);
  const report = s.reportFigures ?? fallbackReportFigures(s);
  const frontline = report.sheet !== PAY_TYPE_MONTHLY;
  const sheetName = L(PAY_TYPE_KEYS[report.sheet ?? PAY_TYPE_MONTHLY] ?? "");
  const reportNote = [
    report.attendanceRate == null ? null : `${L("App::SummaryAttendanceRate")} ${formatPercent(report.attendanceRate)}`,
    report.normalHours == null ? null : `${L("App::SummaryNormalHours")} ${formatDays(report.normalHours)} ${L("App::UnitHour")}`,
    (s.totalWorkMinutes ?? 0) > 0 ? `${L("App::SummaryRegularWorkHours")} ${formatHours(s.totalWorkMinutes)}` : null,
    (report.penaltyDays ?? 0) > 0 ? L("App::SummaryPenaltyIncluded", formatDays(report.penaltyDays)) : null,
    // 月薪表没有出勤率这一列，按总出勤 ÷ 应出勤补一个，括号里写明算法
    !frontline && (report.scheduledDays ?? 0) > 0
      ? `${L("App::SummaryAttendanceRate")} ${formatPercent((report.totalDays ?? 0) / (report.scheduledDays ?? 1))}（${L("App::SummaryMonthlyAttendanceRateNote")}）`
      : null,
  ]
    .filter(Boolean)
    .join(" · ");
  const notEmployedDays = s.notEmployedDays ?? 0;
  const scheduleAdjustmentDays = s.scheduleAdjustmentDays ?? 0;
  const paidRestDays = s.paidRestDays ?? 0;
  // 假别明细里法定假不带假别，单列一项；它不在请假合计里
  const facts: Fact[] = [];
  const none: string[] = [];
  if ((s.leaveDays ?? 0) > 0) {
    facts.push({
      label: L("App::SummaryLeaveTotal"),
      value: `${formatDays(s.leaveDays)} ${L("App::UnitDays")}（${formatHours(s.leaveMinutes)}）`,
      tone: "text-status-info",
      focus: "leave",
    });
  } else {
    none.push(L("App::DayLeaveMinutes"));
  }
  for (const item of leaveBreakdown(s)) {
    facts.push({
      label: item.leaveType === undefined ? L("App::SummaryPublicHolidayDays") : L(LEAVE_TYPE_KEYS[item.leaveType]),
      value: `${formatDays(item.days)} ${L("App::UnitDays")}`,
      tone: item.leaveType === undefined ? undefined : "text-status-info",
    });
  }
  const lateCount = s.lateCount ?? 0;
  const earlyCount = s.earlyLeaveCount ?? 0;
  const times = (count: number, minutes: number | null | undefined) =>
    `${count} ${L("App::UnitTimes")} · ${formatDuration(minutes)}`;
  if (lateCount > 0) {
    facts.push({
      label: L("App::SummaryLate"),
      value: times(lateCount, s.lateMinutes),
      tone: "text-status-warning",
      focus: "late",
    });
  }
  else none.push(L("App::SummaryLate"));
  if (earlyCount > 0) {
    facts.push({
      label: L("App::SummaryEarlyLeave"),
      value: times(earlyCount, s.earlyLeaveMinutes),
      tone: "text-status-warning",
      focus: "early",
    });
  }
  else none.push(L("App::SummaryEarlyLeave"));
  // 两样都有时才报合计：只有一样时合计就是它自己
  if (lateCount > 0 && earlyCount > 0) {
    facts.push({
      label: L("App::SummaryLateEarlyTotal"),
      value: times(lateCount + earlyCount, (s.lateMinutes ?? 0) + (s.earlyLeaveMinutes ?? 0)),
      tone: "text-status-warning",
    });
  }
  if ((s.missingCheckInCount ?? 0) + (s.missingCheckOutCount ?? 0) > 0) {
    facts.push({
      label: L("App::SummaryMissingPunch"),
      value: `${s.missingCheckInCount ?? 0} / ${s.missingCheckOutCount ?? 0}`,
      tone: "text-status-error",
      focus: "missing",
    });
  } else {
    none.push(L("App::SummaryMissingPunchShort"));
  }
  if ((s.makeupCount ?? 0) > 0) {
    facts.push({ label: L("App::SummaryMakeupCount"), value: `${s.makeupCount} ${L("App::UnitTimes")}` });
  }
  else none.push(L("App::SummaryMakeupShort"));
  // 排班异常两项可以点亮：点亮后日历上这几天能就地处理，没排班有打卡还能几天一起处理
  if (props.offSchedulePending > 0) {
    facts.push({
      label: L("App::SummaryOffSchedulePendingDays"),
      value: `${props.offSchedulePending} ${L("App::UnitDays")}`,
      tone: "text-status-warning",
      focus: "offSchedule",
    });
  }
  if (shiftMismatchPendingDays > 0) {
    facts.push({
      label: L("App::SummaryShiftMismatchPendingDays"),
      value: `${formatDays(shiftMismatchPendingDays)} ${L("App::UnitDays")}`,
      tone: "text-status-error",
      focus: "shiftMismatch",
    });
  }
  return (
    <Card className="gap-0 overflow-hidden py-0">
      {/* 格与格之间的线是容器底色从 1px 缝里透出来的：折行之后每一行照样有线，不用按列数算边框 */}
      <div className="flex flex-wrap gap-px bg-border">
        {/* 出勤数照这个人所在的那张月报表：月薪一组四个数，一线两组（周一至周五、周一至周六）各三个数，与导出逐格一致。
            一线的两组是月报里并排的两栏，叠成两行同时看得见，不做成二选一的切换 */}
        <div className="min-w-0 flex-[3_1_22rem] space-y-2 bg-card p-4">
          <div className="flex min-w-0 items-center gap-2">
            <p className="shrink-0 text-sm font-medium">{L("App::SummaryAttendance")}</p>
            <span className="truncate text-xs text-muted-foreground">
              {L("App::SummarySameAsReport", sheetName)}
            </span>
          </div>
          {frontline ? (
            <ReportTable
              columns={[
                L("App::SummaryScheduledDaysFull"),
                L("App::SummaryActualWorkDaysFull"),
                L("App::SummaryAbsenceDays"),
              ]}
              rows={[
                {
                  label: L("App::SummaryMonToFri"),
                  values: [
                    formatDays(report.weekdayScheduledDays),
                    formatDays(report.weekdayActualDays),
                    formatDays(report.weekdayAbsenceDays),
                  ],
                  alert: (report.weekdayAbsenceDays ?? 0) > 0,
                },
                {
                  label: L("App::SummaryMonToSat"),
                  values: [
                    formatDays(report.scheduledDays),
                    formatDays(report.actualDays),
                    formatDays(report.absenceDays),
                  ],
                  alert: (report.absenceDays ?? 0) > 0,
                },
              ]}
            />
          ) : (
            <ReportTable
              columns={[
                L("App::SummaryScheduledDaysFull"),
                L("App::SummaryActualWorkDaysFull"),
                L("App::SummaryTotalAttendanceDaysFull"),
                L("App::SummaryAbsenceDays"),
              ]}
              rows={[
                {
                  values: [
                    formatDays(report.scheduledDays),
                    formatDays(report.actualDays),
                    formatDays(report.totalDays),
                    formatDays(report.absenceDays),
                  ],
                  alert: (report.absenceDays ?? 0) > 0,
                },
              ]}
            />
          )}
          {reportNote ? <p className="text-xs text-muted-foreground tabular-nums">{reportNote}</p> : null}
        </div>
        {notEmployedDays > 0 ? (
          <StatCell label={L("App::SummaryNotEmployedDays")} value={formatDays(notEmployedDays)} />
        ) : null}
        {scheduleAdjustmentDays !== 0 ? (
          <StatCell label={L("App::SummaryScheduleAdjustmentDays")} value={formatDays(scheduleAdjustmentDays)} />
        ) : null}
        {paidRestDays > 0 ? (
          <StatCell label={L("App::SummaryPaidRestDays")} value={formatDays(paidRestDays)} />
        ) : null}
        {/* 小时数是天数的换算，不是并列的第二个指标：摆在数字下面一行，不和天数挤在一格里折行 */}
        <StatCell
          label={L("App::SummaryAbsentDays")}
          tone={absentDays > 0 ? "danger" : "muted"}
          value={formatDays(s.absentDays)}
          note={absentDays > 0 ? formatDuration(s.absentMinutes) : undefined}
        />
        {overtimeShown ? (
          <StatCell
            label={L("App::SummaryOvertime")}
            value={formatDuration(s.overtimeMinutes)}
            wide
            note={
              <>
                <span className="block">
                  {L("App::SummaryMonToFri")} {formatDuration(s.weekdayOvertimeMinutes)} · {overtimeDays.weekday}{" "}
                  {L("App::UnitDays")}
                </span>
                <span className="block">
                  {L("App::SummaryWeekendOvertime")}{" "}
                  {formatDuration((s.saturdayOvertimeMinutes ?? 0) + (s.sundayOvertimeMinutes ?? 0))} ·{" "}
                  {overtimeDays.weekend} {L("App::UnitDays")}
                </span>
              </>
            }
          />
        ) : null}
        {props.machine ? (
          <>
            <StatCell
              label={L("App::OvertimeMachine:TitleValid1")}
              value={formatDuration(props.machine.valid1.totalMinutes)}
              wide
              note={<MachineSplit figures={props.machine.valid1} />}
            />
            <StatCell
              label={L("App::OvertimeMachine:TitleValid2")}
              value={formatDuration(props.machine.valid2.totalMinutes)}
              wide
              note={<MachineSplit figures={props.machine.valid2} />}
            />
          </>
        ) : null}
        <StatCell
          label={L("App::SummaryPendingReview")}
          tone={pending > 0 ? "attention" : "muted"}
          value={`${pending} ${L("App::SummaryPendingReviewUnit")}`}
          note={
            missingWithWork.days > 0
              ? L("App::SummaryPendingMissingWithWork", missingWithWork.days, formatHours(missingWithWork.minutes))
              : undefined
          }
        />
        {props.pendingRequests > 0 ? (
          <StatCell
            label={L("App::SummaryPendingRequests")}
            value={`${props.pendingRequests} ${L("App::SummaryPendingRequestsUnit")}`}
            note={
              <Button type="button" variant="outline" size="sm" className="mt-1" onClick={props.onShowPendingRequests}>
                {L("App::SummaryPendingRequestsView")}
              </Button>
            }
          />
        ) : null}
      </div>
      {/* 请假、迟到早退、缺卡、补卡只列有数的；一格一个 0 会把真正有事的那几项淹掉，没有的合成一句话。
          这是 HR 逐项核对的一行，字号与上面的出勤数同级；色点与日历格同一套颜色，看到数就知道去找哪种格子 */}
      <div className="flex flex-wrap items-end gap-x-2 gap-y-2 border-t px-2 py-2">
        {facts.map((fact) => (
          <FactItem
            key={fact.label}
            fact={fact}
            active={fact.focus !== undefined && fact.focus === props.focus}
            onToggle={() => props.onFocus(fact.focus === props.focus ? null : (fact.focus ?? null))}
          />
        ))}
        {none.length > 0 ? (
          <span className="px-2 py-1.5 text-sm text-muted-foreground">
            {L("App::SummaryNoneOf", none.join("、"))}
          </span>
        ) : null}
      </div>
    </Card>
  );
}

function SetupIssueLine(props: { issue: SetupIssueDto }) {
  const L = useLocalization();
  const { issue } = props;
  const typeKey = SETUP_ISSUE_TYPE_KEYS[issue.type ?? 0];
  const errorKey = issue.errorCode ? errorCodeLocalizationKey(issue.errorCode) : "";
  const errorText = errorKey ? L(errorKey) : "";
  return (
    <li className="flex flex-wrap items-baseline gap-2 text-sm">
      <span>{typeKey ? L(typeKey) : issue.type}</span>
      <span className="text-muted-foreground tabular-nums">
        {issue.type === LEAVE_TO_CONFIRM
          ? L("App::SetupIssueLeaveToConfirm", issue.gapFrom ?? "—", issue.gapTo ?? "—")
          : `${issue.gapFrom || "—"} – ${issue.gapTo || "—"}`}
      </span>
      {issue.errorCode ? (
        <span className="text-muted-foreground">{errorText === errorKey ? issue.errorCode : errorText}</span>
      ) : null}
      {issue.detail ? <span className="text-muted-foreground">{issue.detail}</span> : null}
    </li>
  );
}

/** 一个人一个周期的考勤：概况、月历 / 表格 / 申请 / 纠正四种看法、当日详情抽屉。员工页与各列表的侧边抽屉共用；
 *  inSheet 时不显示回工作台、月报的出口。 */
export function EmployeePeriodView(props: {
  code: string;
  employeeId: string;
  initialDate?: string;
  /** 打开时先点亮的那一项，如从待办清单的【排班】徽标点进来。 */
  initialFocus?: DayFocus;
  inSheet?: boolean;
}) {
  const L = useLocalization();
  const { code, employeeId } = props;
  const deepLinkDate = props.initialDate;
  const query = useGetApiAttendancePeriodsCodeEmployeesEmployeeId(code, employeeId);
  const [mode, setMode] = useState<"calendar" | "table" | "requests" | "wecom" | "machine" | "corrections">("calendar");
  // 从「待审核假勤」卡片点进本月申请时带上审批中的筛选；自己切页签进去的不带
  const [requestStatus, setRequestStatus] = useState<number | undefined>(undefined);
  const [reviewing, setReviewing] = useState<string | null>(deepLinkDate ?? null);
  const [focus, setFocus] = useState<DayFocus | null>(props.initialFocus ?? null);
  const view = query.data;
  const summary = view?.summary;
  const days = view?.days ?? [];
  // 配置问题的巡检查询多，单独取且排在月历之后，不拖慢这个人的考勤数据出现
  const setupIssuesQuery = useGetApiAttendancePeriodsCodeSetupIssues(
    code,
    { EmployeeId: employeeId },
    { query: { enabled: query.isSuccess } },
  );
  const setupIssues = setupIssuesQuery.data?.items ?? [];
  const showOvertime = periodShowsOvertime(summary, days);
  // 日历要靠周期区间铺格子；没有区间时把「日历」项禁掉，免得开关亮着日历却渲染表格
  const hasRange = Boolean(view?.period?.dateFrom && view.period.dateTo);
  const can = usePermissionChecker();
  // 弹性时长接口要 FlexibleHours；没授的人整块不出现，不发必然 403 的请求
  const seesMachine = can(AttendancePermissions.FlexibleHours.Default);
  const machineQuery = useEmployeeOvertimeMachine(
    employeeId,
    view?.period?.dateFrom,
    view?.period?.dateTo,
    seesMachine,
  );
  const machineDays = useMemo(
    () => new Map((machineQuery.data?.days ?? []).map((day) => [day.date ?? "", day])),
    [machineQuery.data],
  );
  const machineTotals = useMemo(() => machineFigures(machineDays.values()), [machineDays]);
  // 人工核算的人没有日行，日历与表格都没内容可切，开关只会误导
  const manual = isManualSettlement(summary?.settlementMode);
  const reviewDay = reviewing === null ? undefined : days.find((day) => day.date === reviewing);
  const machineDay = machineDays.get(reviewDay?.date ?? "");
  // 整月零打卡又没有离职日期的人，当日详情抽屉里要把「登记离职日期」摆在区间豁免旁边
  const suggestLeaveDate =
    Boolean(view?.employment) &&
    !view?.employment?.leaveDate &&
    days.every((day) => (day.punches ?? []).every((punch) => punch.voided));
  // 一条跨日纠正会挂在它覆盖的每一天上，按 Id 去重才是「这个月做过几次纠正」
  // 后端给的是整月全量（含没排班那几天的单与补卡单），逐日明细只挂得上有排班的天
  const requestCount = (view?.requests?.length ?? 0) + (view?.makeups?.length ?? 0);
  const correctionCount = useMemo(
    () => new Set(days.flatMap((day) => activeCorrections(day).map((item) => item.id))).size,
    [days],
  );
  // 表格视图把它放进列定义的 memo 依赖，内联箭头会让整张表的列模型每渲染重建
  const startReview = useCallback((day: DayDto) => setReviewing(day.date ?? null), []);

  const seesSchedule = can(AttendancePermissions.Punches.Default);
  const offScheduleDays = useMemo(() => (seesSchedule ? days.filter(isOffSchedulePending) : []), [days, seesSchedule]);
  const identity = useMemo(
    () => ({
      employeeId,
      employeeName: summary?.employeeName,
      weComAccount: summary?.weComAccount,
      departments: summary?.departmentName,
    }),
    [employeeId, summary?.employeeName, summary?.weComAccount, summary?.departmentName],
  );
  const anomalyActions = useScheduleAnomalyActions(code, identity);
  // 点亮「没排班有打卡」时这几天默认全选，点格子取消或选回；没点亮时格子照常打开当日详情
  const picking = focus === "offSchedule" && mode === "calendar" && anomalyActions.canReview;
  const [picked, setPicked] = useState<ReadonlySet<string> | null>(null);
  const pickedDates = picked ?? new Set(offScheduleDays.map((day) => day.date ?? ""));
  const pickedDays = offScheduleDays.filter((day) => pickedDates.has(day.date ?? ""));
  const togglePick = useCallback(
    (day: DayDto) => {
      const date = day.date ?? "";
      setPicked((current) => {
        const next = new Set(current ?? offScheduleDays.map((d) => d.date ?? ""));
        if (!next.delete(date)) next.add(date);
        return next;
      });
    },
    [offScheduleDays],
  );
  const changeFocus = (next: DayFocus | null) => {
    setFocus(next);
    setPicked(null);
  };

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="space-y-1">
          <h1 className="flex flex-wrap items-baseline gap-2 text-2xl font-normal">
            {summary?.employeeName ?? L("App::EmployeeDays")}
            {summary?.employeeNo ? (
              <span className="text-lg text-muted-foreground tabular-nums">{summary.employeeNo}</span>
            ) : null}
            {summary?.weComAccount ? (
              <span className="text-sm text-muted-foreground">
                {L("App::WeComAccount")} {summary.weComAccount}
              </span>
            ) : null}
            {summary?.payType != null ? (
              <StatusBadge status="neutral" className="self-center">
                {L(PAY_TYPE_KEYS[summary.payType] ?? String(summary.payType))}
              </StatusBadge>
            ) : null}
          </h1>
          {/* 部门、班次、周期是三件事，用间隔点分组；全靠空格并排时读者分不出哪两段是一组 */}
          <p className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm text-muted-foreground">
            {summary?.departmentName ? <span>{summary.departmentName}</span> : null}
            {shiftNames(days) ? <span aria-hidden>·</span> : null}
            {shiftNames(days) ? <span>{shiftNames(days)}</span> : null}
            <span aria-hidden>·</span>
            <span className="tabular-nums">
              {code}
              {view?.period ? ` ${view.period.dateFrom} – ${view.period.dateTo}` : ""}
            </span>
            {view ? (
              <StatusBadge status={view.isSnapshot ? "info" : "neutral"}>
                {L(view.isSnapshot ? "App::DaysSnapshot" : "App::DaysLive")}
              </StatusBadge>
            ) : null}
            {manual ? <StatusBadge status="warning">{L("App::SettlementMode:Manual")}</StatusBadge> : null}
            {isPresumedPresent(summary?.settlementMode) ? (
              <StatusBadge status="info">{L("App::SettlementMode:PresumedPresent")}</StatusBadge>
            ) : null}
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <WeComSyncButton code={code} employeeId={employeeId} />
          {/* 与月报导出同一份 xlsx，只收窄到这个人；人工核算的人也能导，汇总行标「人工」。
           *  原生链接下载，文件名取后端 content-disposition */}
          <PermissionGuard policy={AttendancePermissions.Periods.Export}>
            <Button asChild variant="outline" size="sm">
              <a href={exportUrl("period", code, { format: "xlsx", employeeId })}>
                <Download width={14} height={14} />
                {L("App::ExportStart")}
              </a>
            </Button>
          </PermissionGuard>
          {/* 进这一页多半来自工作台的待办清单，看完一个人要回到清单继续，所以两个出口都给；抽屉里不需要 */}
          {props.inSheet ? null : (
            <>
              <Link
                to="/periods/$code"
                params={{ code }}
                className="whitespace-nowrap text-sm text-muted-foreground underline-offset-4 hover:underline"
              >
                {L("App::BackToWorkbench")}
              </Link>
              <Link
                to="/periods/$code/summaries"
                params={{ code }}
                className="whitespace-nowrap text-sm text-muted-foreground underline-offset-4 hover:underline"
              >
                {L("App::BackToSummaries")}
              </Link>
            </>
          )}
        </div>
      </div>

      {query.isError ? (
        <FormErrorSummary errors={[L("Crud:OperationFailed")]} />
      ) : query.isPending ? (
        <Skeleton className="h-64 rounded-xl" />
      ) : (
        <>
          <AttributionLine
            summary={summary}
            employment={view?.employment}
            days={days}
            employeeId={employeeId}
            periodCode={code}
          />
          <SummaryCard
            summary={summary}
            days={days}
            employeeId={employeeId}
            periodCode={code}
            pendingRequests={pendingRequestCount(view?.requests, view?.makeups)}
            onShowPendingRequests={() => {
              setRequestStatus(REQUEST_STATUS_PENDING);
              setMode("requests");
            }}
            focus={mode === "calendar" ? focus : null}
            // 点的是「日历上哪几天」，人在表格或申请页签时先带回日历
            onFocus={(next) => {
              changeFocus(next);
              if (next !== null && hasRange) setMode("calendar");
            }}
            offSchedulePending={offScheduleDays.length}
            machine={machineTotals}
          />
          {seesMachine ? (
            <OvertimeMachineCard query={machineQuery} figures={manual || !summary ? machineTotals : null} />
          ) : null}

          {/* 视图开关挨着它切换的内容：摆在页头时和同步、导出挤成一排，离日历隔着整块汇总 */}
          {manual ? null : (
            <ToggleGroup
              type="single"
              variant="outline"
              size="sm"
              value={mode}
              // Radix 在再次点击当前项时发空串，那不是一个视图，忽略掉以免两个视图都不渲染。
              onValueChange={(value) => {
                if (
                  value === "calendar" ||
                  value === "table" ||
                  value === "requests" ||
                  value === "wecom" ||
                  value === "machine" ||
                  value === "corrections"
                ) {
                  setMode(value);
                  setRequestStatus(undefined);
                }
              }}
            >
              <ToggleGroupItem value="calendar" disabled={!hasRange}>
                {L("App::DaysViewCalendar")}
              </ToggleGroupItem>
              <ToggleGroupItem value="table">{L("App::DaysViewTable")}</ToggleGroupItem>
              {/* 申请与纠正都是复核的上下文，常驻在日历上方会把日历挤下去，做成并列的看法 */}
              <ToggleGroupItem value="requests">
                {L("App::DaysMonthRequests")} ({requestCount})
              </ToggleGroupItem>
              <ToggleGroupItem value="wecom">{L("App::WeComRecords")}</ToggleGroupItem>
              {seesMachine ? (
                <ToggleGroupItem value="machine" disabled={!hasRange}>
                  {L("App::OvertimeMachine:Records")}
                </ToggleGroupItem>
              ) : null}
              <ToggleGroupItem value="corrections">
                {L("App::Corrections")} ({correctionCount})
              </ToggleGroupItem>
            </ToggleGroup>
          )}

          {manual ? (
            <>
              <p className="text-sm text-muted-foreground">{L("App::DaysManualSettlement")}</p>
              {/* 人工核算的人没有视图切换，有加班卡时直接列在这里 */}
              {[...machineDays.values()].some(hasPunches) ? (
                <OvertimeMachineRecords query={machineQuery} />
              ) : null}
            </>
          ) : mode === "requests" ? (
            <DayRequestsView
              // 状态筛选只在挂载时取初值，换了入口要重新挂载
              key={requestStatus ?? "all"}
              initialStatus={requestStatus}
              days={days}
              period={view?.period}
              requests={view?.requests ?? undefined}
              makeups={view?.makeups ?? undefined}
            />
          ) : mode === "wecom" ? (
            <DayWeComRecordsView code={code} employeeId={employeeId} />
          ) : mode === "machine" ? (
            <OvertimeMachineRecords query={machineQuery} />
          ) : mode === "corrections" ? (
            <DayCorrectionsView
              employeeId={employeeId}
              employeeName={summary?.employeeName ?? undefined}
              periodCode={code}
              dateFrom={view?.period?.dateFrom ?? ""}
              dateTo={view?.period?.dateTo ?? ""}
              days={days}
            />
          ) : mode === "calendar" && hasRange ? (
            <DayCalendarView
              days={days}
              dateFrom={view?.period?.dateFrom ?? ""}
              dateTo={view?.period?.dateTo ?? ""}
              selectedDate={reviewing ?? undefined}
              onSelect={startReview}
              focus={focus}
              onClearFocus={() => changeFocus(null)}
              showOffSchedule={seesSchedule}
              machineDays={machineDays}
              picking={picking ? { picked: pickedDates, onToggle: togglePick } : undefined}
              footer={
                picking ? (
                  <OffSchedulePickBar
                    picked={pickedDays.length}
                    total={offScheduleDays.length}
                    canSchedule={anomalyActions.canSchedule}
                    onReview={() => anomalyActions.review(pickedDays)}
                    onSchedule={() => anomalyActions.schedule(pickedDays)}
                    onExit={() => changeFocus(null)}
                  />
                ) : null
              }
            />
          ) : (
            <DayTableView
              days={days}
              employeeId={employeeId}
              onReview={startReview}
              showOvertime={showOvertime}
              machineDays={machineTotals ? machineDays : undefined}
            />
          )}

          {setupIssuesQuery.isError ? <FormErrorSummary errors={[L("Crud:OperationFailed")]} /> : null}
          {setupIssues.length > 0 ? (
            <div className="space-y-2 rounded-xl border border-border p-4">
              <p className="text-sm text-muted-foreground">{L("App::DaysSetupIssues")}</p>
              <ul className="space-y-1">
                {setupIssues.map((issue, index) => (
                  <SetupIssueLine key={`${issue.type}-${issue.gapFrom}-${index}`} issue={issue} />
                ))}
              </ul>
            </div>
          ) : null}
        </>
      )}

      {/* 抽屉里的表单按「这一天」播种默认值，换一天必须换一份实例，否则会带着上一天的草稿。 */}
      {reviewDay ? (
        <ReviewSheet
          key={reviewDay.date}
          open
          onOpenChange={(open) => (open ? undefined : setReviewing(null))}
          day={reviewDay}
          employeeId={employeeId}
          employeeName={summary?.employeeName ?? undefined}
          periodCode={code}
          suggestLeaveDate={suggestLeaveDate}
          showOvertime={showOvertime}
          scheduleAnomalies={seesSchedule ? anomalyActions : undefined}
          overtimeMachine={
            machineDay ? <OvertimeMachineDayBlock day={machineDay} /> : undefined
          }
        />
      ) : null}
      {anomalyActions.dialogs}
    </section>
  );
}

/** 点亮「没排班有打卡」后日历下面的一行：选了几天，和对这几天的两个动作；一天没选时按钮不出现。 */
function OffSchedulePickBar(props: {
  picked: number;
  total: number;
  canSchedule: boolean;
  onReview: () => void;
  onSchedule: () => void;
  onExit: () => void;
}) {
  const L = useLocalization();
  return (
    <div className="flex flex-wrap items-center gap-2 rounded-lg border border-border bg-muted/40 px-3 py-2 text-sm">
      <span className="tabular-nums">{L("App::OffSchedulePick:Selected", props.picked, props.total)}</span>
      {props.picked > 0 ? (
        <>
          <Button type="button" variant="outline" size="sm" onClick={props.onReview}>
            {L("App::OffScheduleDay:NoChange")}
          </Button>
          {props.canSchedule ? (
            <Button type="button" variant="outline" size="sm" onClick={props.onSchedule}>
              {L("App::OffScheduleDay:Schedule")}
            </Button>
          ) : null}
        </>
      ) : null}
      <Button type="button" variant="ghost" size="sm" className="ml-auto" onClick={props.onExit}>
        {L("App::OffSchedulePick:Exit")}
      </Button>
    </div>
  );
}

/** 列表与对账页点姓名：侧边抽屉里看这个人的整月（月历为主），不离开原页面。 */
export function EmployeePeriodSheet(props: {
  code: string;
  employeeId: string | null;
  initialDate?: string;
  initialFocus?: DayFocus;
  title?: string;
  onOpenChange: (open: boolean) => void;
}) {
  const L = useLocalization();
  const [fullScreen, setFullScreen] = useState(false);
  const toggleLabel = L(fullScreen ? "App::ExitFullScreen" : "App::EnterFullScreen");
  const ToggleIcon = fullScreen ? Minimize2 : Maximize2;
  return (
    <Sheet open={props.employeeId !== null} onOpenChange={props.onOpenChange}>
      <SheetContent className={cn("w-full overflow-y-auto", fullScreen ? "sm:max-w-none" : "sm:max-w-5xl")}>
        <SheetHeader className="sr-only">
          <SheetTitle>{props.title ?? ""}</SheetTitle>
        </SheetHeader>
        <button
          type="button"
          aria-label={toggleLabel}
          title={toggleLabel}
          onClick={() => setFullScreen((value) => !value)}
          className="absolute top-4 right-10 rounded-xs opacity-70 ring-offset-background transition-opacity hover:opacity-100 focus:ring-2 focus:ring-ring focus:ring-offset-2 focus:outline-hidden"
        >
          <ToggleIcon width={16} height={16} />
        </button>
        {/* 右上角的按钮是绝对定位的，内容让出它们的高度，免得盖住视图开关与导出 */}
        <div className="p-4 pt-12">
          {props.employeeId ? (
            <EmployeePeriodView
              code={props.code}
              employeeId={props.employeeId}
              initialDate={props.initialDate}
              initialFocus={props.initialFocus}
              inSheet
            />
          ) : null}
        </div>
      </SheetContent>
    </Sheet>
  );
}

/** 对账页点日期：直接打开这一天的当日详情（可在里面纠正），不铺整月。 */
export function EmployeeDaySheet(props: {
  code: string;
  target: { employeeId: string; date: string } | null;
  onClose: () => void;
}) {
  const { target } = props;
  const query = useGetApiAttendancePeriodsCodeEmployeesEmployeeId(props.code, target?.employeeId ?? "", {
    query: { enabled: target !== null },
  });
  const day = target ? query.data?.days?.find((d) => d.date === target.date) : undefined;
  if (!target || !day) return null;
  const days = query.data?.days ?? [];
  return (
    <ReviewSheet
      key={`${target.employeeId}|${day.date}`}
      open
      onOpenChange={(open) => (open ? undefined : props.onClose())}
      day={day}
      employeeId={target.employeeId}
      employeeName={query.data?.summary?.employeeName ?? undefined}
      periodCode={props.code}
      showOvertime={periodShowsOvertime(query.data?.summary, days)}
      suggestLeaveDate={
        Boolean(query.data?.employment) &&
        !query.data?.employment?.leaveDate &&
        days.every((d) => (d.punches ?? []).every((punch) => punch.voided))
      }
    />
  );
}
