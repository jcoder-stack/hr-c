import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { ChevronDown, CircleHelp, Loader2, Paperclip, X } from "lucide-react";
import { Fragment, type ReactNode, useEffect, useRef, useState } from "react";
import {
  getGetApiAttendanceCorrectionsQueryKey,
  usePostApiAttendanceCorrections,
  usePostApiAttendanceCorrectionsPreview,
} from "@/api/endpoints/correction/correction";
import { getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey } from "@/api/endpoints/period-summary/period-summary";
import type {
  JcStackAttendanceCorrectionCorrectionDto as CorrectionDto,
  JcStackAttendanceCorrectionCreateCorrectionDto as CreateCorrectionDto,
  JcStackAttendanceCalculationDayFiguresDto as DayFiguresDto,
  JcStackAttendanceCorrectionCorrectionPreviewDto as PreviewDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementPeriodDayPunchDto as PunchDto,
  JcStackAttendanceSettlementPeriodDayRequestDto as RequestDto,
  JcStackAttendanceSettlementPeriodDayRequestOverlapDto as RequestOverlapDto,
} from "@/api/models";
import { abpErrorToFieldErrors } from "@/components/abp/crud/abp-form-errors";
import type { Status } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { formatIso, ISO_DATE, parseIso } from "@/components/date-picker/date-io";
import { DatePicker } from "@/components/date-picker/date-picker";
import {
  CORRECTED_METRICS,
  CORRECTION_ATTACHMENT_ACCEPT,
  CORRECTION_KIND,
  CORRECTION_KIND_KEYS,
  CORRECTION_STATUS,
  CORRECTION_STATUS_KEYS,
  CORRECTION_STATUS_TONE,
  type CorrectionFormValues,
  canChooseGranularity,
  correctionErrors,
  dayReviewState,
  DURATION_UNIT,
  emptyCorrectionForm,
  expectedWindowShifts,
  foldedVerdicts,
  GRANULARITY,
  isHalfDayRequest,
  payloadErrors,
  rangeDayCount,
  rawIfDiffers,
  REQUEST_KIND,
  REQUEST_STATUS_APPROVED,
  REQUEST_STATUS_KEYS,
  approvedFirst,
  REQUEST_STATUS_TONE,
  toCreateCorrectionBody,
  toCreateCorrectionDto,
  validateAttachments,
  hasExpectedWindow,
  noSegmentsReasonKey,
} from "@/components/attendance/corrections";
import { canConfirmDay, systemRevokeReason } from "@/components/attendance/confirm-review";
import { hasMissingPunch } from "@/components/attendance/missing-punch";
import { isPresumedPresent } from "@/components/attendance/settlement-mode";
import { MATCH_DECIDED_BY } from "@/components/attendance/shift-match";
import { formatRequestDayPart, formatRequestSpan } from "@/components/attendance/request-span";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { dayOfWeek, formatInstant } from "@/components/attendance/time";
import { clerkDayCorrection, clerkDayFigures } from "@/routes/_layout/_authed/periods/$code/-clerk-day";
import { overtimeBreakdown } from "@/routes/_layout/_authed/periods/$code/-overtime";
import { punchSourceKey } from "@/components/attendance/punch-source";
import { useDurationFormat, useHoursFormat, useMetricFormat } from "@/components/attendance/time-format";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { TimeInput } from "@/components/form/time-input";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
} from "@/components/ui/sheet";
import { Textarea } from "@/components/ui/textarea";
import { Tooltip, TooltipContent, TooltipProvider, TooltipTrigger } from "@/components/ui/tooltip";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import { ASSIGNMENT_SOURCE_KEYS } from "@/routes/_layout/_authed/assignments/-assignment-form";
import {
  DAY_PART_KEYS,
  DURATION_UNIT_KEYS,
} from "@/routes/_layout/_authed/requests/-request-columns";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import {
  CALCULATED_REASON_KEYS,
  DAY_KIND_KEYS,
  ISSUE_FLAG,
  issueFlagKeys,
} from "@/routes/_layout/_authed/periods/-employee-days";
import {
  timeOfDay,
  WEEKDAY_KEYS,
} from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { daySeverity, SEVERITY_TONE } from "@/routes/_layout/_authed/periods/-day-calendar";
import { type DayIssue, dayIssues, workFigureState } from "@/routes/_layout/_authed/periods/$code/-day-verdict";
import { compareDayGroups } from "@/routes/_layout/_authed/periods/$code/-group-comparison";
import { ConfirmDialog } from "@/routes/_layout/_authed/periods/$code/-confirm-dialog";
import { useFollowRecalculation } from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";
import { mismatchedPunches } from "@/routes/_layout/_authed/periods/$code/-shift-mismatch";
import { BASIS_KEYS, COMPARISON_KEYS } from "@/routes/_layout/_authed/periods/$code/-overtime-review";
import { TerminateDialog } from "@/routes/_layout/_authed/periods/$code/-terminate-dialog";
import { OFF_SCHEDULE_REASON_KEYS } from "@/routes/_layout/_authed/periods/$code/-off-schedule-review-dialog";
import type { useScheduleAnomalyActions } from "@/routes/_layout/_authed/periods/$code/-schedule-anomaly-actions";
import { unwrittenTimes } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";

type ScheduleAnomalyActions = ReturnType<typeof useScheduleAnomalyActions>;

const PUNCH_SIDE_WARNINGS = new Set(["ReversedPunchUnpaired", "MakeupSideMismatch"]);

const PUNCH_KIND_KEYS: Record<number, string> = {
  0: "App::PunchKind:Normal",
  1: "App::PunchKind:Outing",
};

const REQUEST_KIND_KEYS: Record<number, string> = {
  0: "App::RequestKind:Leave",
  1: "App::RequestKind:Outing",
  2: "App::RequestKind:BusinessTrip",
};

const KIND_OPTIONS = [
  CORRECTION_KIND.AddPunch,
  CORRECTION_KIND.VoidPunch,
  CORRECTION_KIND.AddRequest,
  CORRECTION_KIND.ExcuseDay,
];

const EXCUSABLE_FLAGS: [bit: number, key: string][] = [
  [ISSUE_FLAG.Late, "App::IssueFlag:Late"],
  [ISSUE_FLAG.EarlyLeave, "App::IssueFlag:EarlyLeave"],
  [ISSUE_FLAG.MissingCheckIn, "App::IssueFlag:MissingCheckIn"],
  [ISSUE_FLAG.MissingCheckOut, "App::IssueFlag:MissingCheckOut"],
  [ISSUE_FLAG.Absent, "App::IssueFlag:Absent"],
];

const VISIBLE_EVIDENCE_ROWS = 3;

const CORRECTION_KIND_NAMES: Record<number, string> = {
  [CORRECTION_KIND.AddPunch]: "AddPunch",
  [CORRECTION_KIND.VoidPunch]: "VoidPunch",
  [CORRECTION_KIND.AddRequest]: "AddRequest",
  [CORRECTION_KIND.ExcuseDay]: "ExcuseDay",
  [CORRECTION_KIND.Confirm]: "Confirm",
  [CORRECTION_KIND.ConfirmSchedule]: "ConfirmSchedule",
};

const FORM_ID = "correction-form";

/** 自动预览的防抖：干跑要把区间内每天都算一遍，敲一下就发一次太重。 */
const AUTO_PREVIEW_DELAY_MS = 500;

/**
 * 结论带说不完的那几句「为什么」：班次与打卡对不上的是哪几张卡、打卡方向的提示、没通过的申请。
 * 没有排班、应打几次卡这类已经由状态行、异常行和时刻表说清了，这里不再重复。
 */
function WhyLine(props: { day: DayDto }) {
  const L = useLocalization();
  const { day } = props;
  const unapproved = (day.requestDetails ?? []).filter(
    (request) => request.status !== REQUEST_STATUS_APPROVED,
  ).length;
  const mismatched = mismatchedPunches(day)
    .map((punch) =>
      L(
        "App::ShiftMismatchPunch",
        timeOfDay(punch.atLocal),
        L(punch.side === 0 ? "App::PunchType:CheckIn" : "App::PunchType:CheckOut"),
        L(punch.usedAs === 0 ? "App::PunchType:CheckIn" : "App::PunchType:CheckOut"),
      ),
    )
    .join("；");
  // 打卡方向的两条提示要在复核原因里说：没配上对的反向卡后端按时刻归入、不判班次不符，HR 得知道为什么
  const punchSideNotes = (day.warnings ?? [])
    .filter((code) => PUNCH_SIDE_WARNINGS.has(code))
    .map((code) => L("App::ReviewWhyNote", L(`App::CalcWarning:${code}`)));
  const clauses = [
    mismatched ? L("App::ShiftMismatchWhy", mismatched) : null,
    ...punchSideNotes,
    unapproved > 0 ? L("App::ReviewWhyUnapproved", unapproved) : null,
  ].filter(Boolean);
  const shiftMismatchPending = ((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) !== 0;
  if (clauses.length === 0 && !shiftMismatchPending) return null;
  return (
    <div className="space-y-1">
      {clauses.length > 0 ? (
        <p className="text-sm text-muted-foreground">{clauses.join("")}</p>
      ) : null}
      {shiftMismatchPending ? (
        <p className="text-sm text-muted-foreground">{L("App::ShiftMismatchPending")}</p>
      ) : null}
    </div>
  );
}

/**
 * 按打卡匹配班次的组：这天的班次是怎么定下来的。没卡或只有下班卡的天按默认班次判，
 * 不说清会被当成排班就是这个班——这两种是例外，写成一行；按打卡、按单据定的是常态，收进悬停。
 */
function ShiftMatchLine(props: { day: DayDto }) {
  const L = useLocalization();
  const { day } = props;
  const shiftName = day.shiftName ?? "";
  const text =
    day.decidedBy === MATCH_DECIDED_BY.MatchedByDefault
      ? L("App::ShiftMatch:DayByDefault", shiftName)
      : day.decidedBy === MATCH_DECIDED_BY.MatchPending
        ? L("App::ShiftMatch:DayPending", shiftName)
        : null;
  return text ? <p className="text-sm text-muted-foreground">{text}</p> : null;
}

function ShiftMatchHint(props: { day: DayDto }) {
  const L = useLocalization();
  const { day } = props;
  const shiftName = day.shiftName ?? "";
  const text =
    day.decidedBy === MATCH_DECIDED_BY.MatchedByPunch
      ? L("App::ShiftMatch:DayByPunch", shiftName)
      : day.decidedBy === MATCH_DECIDED_BY.MatchedByRequest
        ? L("App::ShiftMatch:DayByRequest", shiftName)
        : null;
  return text ? <Hint>{text}</Hint> : null;
}

function SectionTitle(props: { children: string }) {
  return <h3 className="text-sm font-medium">{props.children}</h3>;
}

const TAG_TONE: Record<Status, string> = {
  success: "border-status-success/35 text-status-success",
  info: "border-status-info/35 text-status-info",
  warning: "border-status-warning/35 text-status-warning",
  error: "border-status-error/35 text-status-error",
  neutral: "border-border text-muted-foreground",
};

/**
 * 证据行与数字旁的小标：描边、不带色点，比 StatusBadge 小一号。
 * 这里一行里常常并排两三个，用 StatusBadge 的尺寸会把行撑高、还盖过它标注的那个数。
 */
function Tag(props: { status: Status; children: ReactNode }) {
  return (
    <span
      className={cn(
        "inline-flex shrink-0 items-center rounded-full border bg-card px-[7px] py-px text-[11px] leading-normal whitespace-nowrap",
        TAG_TONE[props.status],
      )}
    >
      {props.children}
    </span>
  );
}

function EvidenceLabel(props: { label: string; count?: number }) {
  return (
    <span className="w-[54px] shrink-0 text-xs leading-normal whitespace-nowrap text-muted-foreground">
      {props.label}
      {props.count ? <span className="tabular-nums"> {props.count}</span> : null}
    </span>
  );
}

/**
 * 证据的一行：标签在左、一句话的结论在右，细节收在里面点开才展。
 * 每块证据各占一张带标题的卡时，正常的一天也要翻两屏才看得完。
 */
function EvidenceRow(props: {
  label: string;
  count?: number;
  summary: ReactNode;
  /** 摊开之后换一句说法（收着时说有几条，摊开后说这些是什么）。 */
  openSummary?: ReactNode;
  defaultOpen?: boolean;
  muted?: boolean;
  children?: ReactNode;
}) {
  const [open, setOpen] = useState(props.defaultOpen ?? false);
  const head = (
    <>
      <EvidenceLabel label={props.label} count={props.count} />
      <span className="flex min-w-0 flex-1 flex-wrap items-center gap-x-1.5 gap-y-1 text-[14px] leading-normal">
        {open && props.openSummary ? props.openSummary : props.summary}
      </span>
    </>
  );
  const rowClass = cn(
    "flex w-full items-center gap-2.5 px-3 py-2 text-left",
    props.muted ? "opacity-70" : undefined,
  );
  if (!props.children) return <div className={rowClass}>{head}</div>;
  return (
    <div>
      <button
        type="button"
        aria-expanded={open}
        onClick={() => setOpen((current) => !current)}
        className={rowClass}
      >
        {head}
        <ChevronDown
          width={12}
          height={12}
          className={cn("shrink-0 text-muted-foreground", open ? "rotate-180" : undefined)}
        />
      </button>
      {open ? (
        <div className="space-y-1.5 px-3 pt-0.5 pb-2.5 text-xs text-muted-foreground sm:pl-[76px]">
          {props.children}
        </div>
      ) : null}
    </div>
  );
}

/** 同一类证据超过三行就折起来：一个人一个月可能有十几条申请，全摊开会把别的证据挤出屏幕。 */
function EvidenceRows(props: { items: ReactNode[] }) {
  const L = useLocalization();
  const [expanded, setExpanded] = useState(false);
  const hidden = props.items.length - VISIBLE_EVIDENCE_ROWS;
  return (
    <>
      {expanded ? props.items : props.items.slice(0, VISIBLE_EVIDENCE_ROWS)}
      {hidden > 0 ? (
        <button
          type="button"
          onClick={() => setExpanded(!expanded)}
          className="w-full px-3 py-1.5 text-left text-xs text-muted-foreground sm:pl-[76px]"
        >
          {expanded ? L("App::CorrectionShowLess") : L("App::CorrectionShowAll", hidden)}
        </button>
      ) : null}
    </>
  );
}

/** 天天一样的说明（口径、填写要求）收进悬停：摊在外面会把这天真正不同的东西埋掉。 */
function Hint(props: { children: string }) {
  return (
    <TooltipProvider>
      <Tooltip>
        <TooltipTrigger asChild>
          <button type="button" aria-label={props.children} className="inline-flex text-muted-foreground">
            <CircleHelp width={14} height={14} />
          </button>
        </TooltipTrigger>
        <TooltipContent className="max-w-72">{props.children}</TooltipContent>
      </Tooltip>
    </TooltipProvider>
  );
}

const timeRange = (from: string, to: string) => `${timeOfDay(from)} → ${timeOfDay(to)}`;

/**
 * 应到应走与实际并排成一张两行表：一段一列，上面写这天真正要求的到走时刻、下面写实际。
 * 逐段一行的写法在四段班上要占八行，抽屉里翻不完。
 *
 * 上面那行渲染 Expected 而不是班次的名义区间：弹性班的名义区间是 [最早可到, 最晚该走]
 * 的外包络，两个端点属于两种情形，凑成一对就是一天里做不到的要求。
 */
export type PlanExtraColumn = {
  /** 上面一行：应到应走的位置写这列对照的依据（如加班申请时段）。 */
  expected: ReactNode;
  expectedTone?: "warning";
  actual: ReactNode;
  actualTone?: "error";
  /** 跟在实际后面的灰字（如早走、超出申请多少）。 */
  note?: string;
  /** 实际下面一行小字（如实际分钟折成的小时）。 */
  sub?: string;
};

export function PlanVsActual(props: {
  day: DayDto;
  /** 上面的结论带已经说了这天为什么没有时刻可对（休息日、无出勤要求、未核算），不再占一块重复一遍。 */
  omitWhenEmpty?: boolean;
  /** 右边多一列（一线核对的加班），宽一些；有它时即使这天没有班段也照样摆表。 */
  extra?: PlanExtraColumn;
}) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const segments = props.day.segments ?? [];
  // 整天的应到应走都是零宽：这天一分钟出勤都不要求（被已通过的假勤盖满），
  // 摆一张「17:30 / 17:30」的表比不摆更糟——它看着像算错了
  if (segments.length > 0 && !segments.some(hasExpectedWindow) && !props.extra) {
    return props.omitWhenEmpty ? null : <Empty>{L("App::DayNoAttendanceRequired")}</Empty>;
  }
  // 标不标由整天的标志位定：豁免过的迟到段上分钟数还在，照段去标会把已处理的再涂黄
  const dayFlags = props.day.issueFlags ?? 0;
  const slots = segments.flatMap((segment) => {
    const required = hasExpectedWindow(segment);
    const flags = (segment.flags ?? 0) & dayFlags;
    return [
      {
        key: `${segment.index}-in`,
        expected: required ? timeOfDay(segment.expectedStartLocal) : "",
        actual: timeOfDay(segment.checkInLocal),
        missing: (flags & ISSUE_FLAG.MissingCheckIn) !== 0,
        off: (dayFlags & ISSUE_FLAG.Late) !== 0 ? (segment.lateMinutes ?? 0) : 0,
        sign: "+",
      },
      {
        key: `${segment.index}-out`,
        expected: required ? timeOfDay(segment.expectedEndLocal) : "",
        actual: timeOfDay(segment.checkOutLocal),
        missing: (flags & ISSUE_FLAG.MissingCheckOut) !== 0,
        off: (dayFlags & ISSUE_FLAG.EarlyLeave) !== 0 ? (segment.earlyLeaveMinutes ?? 0) : 0,
        sign: "−",
      },
    ];
  });
  const shifts = expectedWindowShifts(props.day);
  const extra = props.extra;
  if (slots.length === 0 && !extra) {
    if (props.omitWhenEmpty) return null;
    return <Empty>{L(noSegmentsReasonKey(props.day, DAY_KIND_KEYS, CALCULATED_REASON_KEYS) ?? "App::CorrectionNoSegments")}</Empty>;
  }
  return (
    <div className="space-y-2">
      <div className="overflow-hidden rounded-lg border border-border bg-card text-sm leading-normal">
        {/* 行头留 5rem：「应到应走」比原先的「应打卡」多一个字，4rem 会折成两行 */}
        <div
          className="grid"
          style={{ gridTemplateColumns: `5rem ${slots.map(() => "minmax(0, 1fr)").join(" ")}${extra ? " minmax(0, 1.8fr)" : ""}` }}
        >
          <div className="flex items-center bg-muted/40 px-2.5 py-[7px] text-xs text-muted-foreground">
            {L("App::CorrectionExpected")}
          </div>
          {slots.map((slot) => (
            <div key={slot.key} className="bg-muted/40 px-2.5 py-[7px] text-[14px] text-muted-foreground tabular-nums">
              {slot.expected || "—"}
            </div>
          ))}
          {extra ? (
            <div className={cn("bg-muted/40 px-2.5 py-[7px] text-[14px] tabular-nums", extra.expectedTone === "warning" ? "text-status-warning" : "text-muted-foreground")}>
              {extra.expected}
            </div>
          ) : null}
          <div className="flex items-center border-t border-border px-2.5 py-[7px] text-[15px] font-medium text-muted-foreground">
            {L("App::CorrectionActual")}
          </div>
          {slots.map((slot) => (
            <div
              key={slot.key}
              className={cn(
                "flex items-center border-t border-border px-2.5 py-[7px] text-[15px] font-medium tabular-nums",
                slot.actual
                  ? slot.off > 0
                    ? "bg-status-warning/15 text-status-warning"
                    : undefined
                  : slot.missing
                    ? "bg-status-error/15 text-status-error"
                    : "text-destructive",
              )}
            >
              {slot.actual || (slot.missing ? L("App::DaySlotMissing") : "—")}
              {slot.actual && slot.off > 0 ? (
                <span className="ml-1.5 text-[11px] font-normal">
                  {slot.sign}
                  {formatDuration(slot.off)}
                </span>
              ) : null}
            </div>
          ))}
          {extra ? (
            <div
              className={cn(
                "flex flex-col justify-center border-t border-border px-2.5 py-[7px] text-[15px] font-medium tabular-nums",
                extra.actualTone === "error" && "bg-status-error/15 text-status-error",
              )}
            >
              <span className="flex flex-wrap items-baseline gap-x-1.5">
                {extra.actual}
                {extra.note ? <span className="text-[11px] font-normal text-muted-foreground">{extra.note}</span> : null}
              </span>
              {extra.sub ? <span className="text-[11px] font-normal text-muted-foreground">{extra.sub}</span> : null}
            </div>
          ) : null}
        </div>
      </div>
      {shifts.map((shift) => (
        <p key={shift.index} className="text-xs text-muted-foreground">
          {shift.covered
            ? L("App::ReviewExpectedCovered", timeRange(shift.plannedStartLocal, shift.plannedEndLocal))
            : L(
                shift.cause === "request"
                  ? "App::ReviewExpectedNarrowed"
                  : "App::ReviewExpectedFlexible",
                timeRange(shift.plannedStartLocal, shift.plannedEndLocal),
                timeRange(shift.expectedStartLocal, shift.expectedEndLocal),
              )}
        </p>
      ))}
    </div>
  );
}

/**
 * 考勤组对照：企微规则、花名册、系统分配三方。三方都有且指向同一个组时只占一行；
 * 对不上才摊开三行，并把与系统分配不同的那一方标出来，跟列表页的对照列呼应。
 */
function GroupsRow(props: { day: DayDto }) {
  const L = useLocalization();
  const { day } = props;
  const comparison = compareDayGroups(day);
  const rosterText = comparison.roster
    ? "unmatched" in comparison.roster
      ? comparison.roster.raw
        ? L("App::DayGroupsUnmatchedWithRaw", comparison.roster.raw)
        : L("App::DayGroupsUnmatched")
      : comparison.roster.name
    : "—";
  const sourceKey =
    comparison.assigned?.source == null ? undefined : ASSIGNMENT_SOURCE_KEYS[comparison.assigned.source];
  const assignedText = [comparison.assigned?.name ?? "—", sourceKey ? L(sourceKey) : null]
    .filter(Boolean)
    .join(" · ");
  // 与系统分配指向不同的组、或自己就说不清（规则名不认识、花名册未匹配）的一方
  const differs = (id: string | null | undefined, unclear: boolean) =>
    unclear || Boolean(id && day.assignedGroupId && id !== day.assignedGroupId);
  const rows: [label: string, value: ReactNode, off: boolean][] = [
    [
      L("App::DayGroupsWeCom"),
      <>
        {comparison.wecom?.name ?? "—"}
        {comparison.wecom?.unknown ? L("App::DayGroupsUnknownRuleSuffix") : null}
      </>,
      differs(day.weComRuleGroupId, comparison.wecom?.unknown ?? false),
    ],
    [L("App::DayGroupsRoster"), rosterText, differs(day.rosterGroupId, Boolean(day.rosterGroupUnmatched))],
    [L("App::DayGroupsAssigned"), assignedText, false],
  ];
  const allThree = Boolean(comparison.wecom && comparison.roster && comparison.assigned);
  return (
    <EvidenceRow
      label={L("App::DayEvidence:Group")}
      defaultOpen={comparison.mismatch}
      summary={
        comparison.mismatch ? (
          <Tag status="warning">{L("App::DayGroupsThreeWayMismatch")}</Tag>
        ) : (
          <>
            <span>{comparison.assigned?.name ?? comparison.wecom?.name ?? rosterText}</span>
            {allThree ? <Tag status="neutral">{L("App::DayGroupsThreeWayAgree")}</Tag> : null}
          </>
        )
      }
    >
      <div className="grid grid-cols-[6.5em_1fr] gap-x-2.5 gap-y-[3px] text-[13px] leading-normal">
        {rows.map(([label, value, off]) => (
          <Fragment key={label}>
            <span className="text-xs leading-[inherit] text-muted-foreground">{label}</span>
            <span className={off ? "text-status-warning" : "text-foreground"}>{value}</span>
          </Fragment>
        ))}
      </div>
    </EvidenceRow>
  );
}

/** 空态也占一块地方：否则有数据的块是卡片、没数据的块只剩一行裸字，纵向节奏会断。 */
function Empty(props: { children: string }) {
  return (
    <p className="rounded-lg border border-dashed border-border px-3 py-2 text-sm text-muted-foreground">
      {props.children}
    </p>
  );
}

/**
 * 加班一行：时段、实际多少记成多少、核对到哪一步；点开才是取整口径与申请对照。
 * 口径那句是配置转述，天天一样，摊在外面只会盖住这天真正不同的那个数。
 */
function OvertimeRow(props: { day: DayDto }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const { day } = props;
  const breakdown = overtimeBreakdown(day.overtimeDetail, day.date ?? "");
  const review = day.overtimeReview;
  if (!breakdown && !review) return null;
  const badge = overtimeReviewBadge(day, L);
  const spans = (breakdown?.spans ?? []).map(
    (span) => `${span.start}–${span.endNextDay ? `${L("App::NextDay")} ` : ""}${span.end}`,
  );
  const summary = breakdown
    ? [
        spans.join("、"),
        L(
          "App::DayOvertimeLine",
          formatDuration(breakdown.measuredMinutes),
          formatDuration(day.overtimeMinutes),
        ),
      ].join(" · ")
    : L("App::DayOvertimeReviewSystem", formatDuration(review?.systemMinutes));
  const precision = breakdown
    ? breakdown.precision.arg === undefined
      ? L(breakdown.precision.key)
      : L(breakdown.precision.key, breakdown.precision.arg)
    : "";
  const rule = breakdown
    ? [
        ...(breakdown.minimumMinutes === undefined
          ? []
          : [L("App::DayOvertimeMinimum", formatDuration(breakdown.minimumMinutes))]),
        breakdown.modeKey ? L("App::DayOvertimeRule", precision, L(breakdown.modeKey)) : precision,
        ...(breakdown.toleranceMinutes === undefined
          ? []
          : [L("App::DayOvertimeTolerance", formatDuration(breakdown.toleranceMinutes))]),
        ...(breakdown.capMinutes === undefined
          ? []
          : [L("App::DayOvertimeCap", formatDuration(breakdown.capMinutes))]),
        ...(day.overtimeDetail?.wholeDay ? [L("App::DayOvertimeWholeDay")] : []),
      ].join(" · ")
    : null;
  const reviewed = review
    ? [
        L(
          "App::DayOvertimeReviewRequested",
          review.requestedMinutes === null || review.requestedMinutes === undefined
            ? L("App::OvertimeReview:NoRequest")
            : formatDuration(review.requestedMinutes),
        ),
        L("App::DayOvertimeReviewSystem", formatDuration(review.systemMinutes)),
        L("App::DayOvertimeReviewEffective", formatDuration(review.effectiveMinutes)),
      ].join(" · ")
    : null;
  return (
    <EvidenceRow
      label={L("App::DayOvertimeMinutes")}
      summary={
        <>
          <span className="tabular-nums">{summary}</span>
          {badge ? <Tag status={badge.status}>{badge.text}</Tag> : null}
        </>
      }
    >
      {rule ? <p className="tabular-nums">{rule}</p> : null}
      {reviewed ? <p className="tabular-nums">{reviewed}</p> : null}
    </EvidenceRow>
  );
}

/** 一张卡做成一枚 chip：抽屉里横着排，四段班八张卡也只占一两行。不在当天的卡要带上日期才读得出归属。 */
export function PunchChip(props: { punch: PunchDto; withDate?: boolean }) {
  const L = useLocalization();
  const { punch } = props;
  // 企微卡都是企微来的，标来源是噪声；标上下班才看得出这张卡在当天算哪一头。补卡、手工这类来源才值得标。
  const sideKey = punch.side == null ? undefined : punch.side === 0 ? "App::PunchCard:CheckIn" : "App::PunchCard:CheckOut";
  const sourceKey = punch.source === 0 ? undefined : punchSourceKey(punch);
  // 「正常」是绝大多数卡的取值，写出来只是噪声；外出才值得标出来
  const kindKey =
    punch.kind === undefined || punch.kind === 0 ? undefined : PUNCH_KIND_KEYS[punch.kind];
  return (
    <li
      className={cn(
        "flex items-center gap-1 rounded-md border border-border bg-card px-1.5 py-px",
        punch.voided || punch.superseded ? "opacity-70" : undefined,
      )}
    >
      <span className={cn("text-sm tabular-nums", punch.voided ? "line-through" : undefined)}>
        {props.withDate ? `${punch.atLocal?.slice(5, 10)} ` : null}
        {timeOfDay(punch.atLocal)}
      </span>
      {sideKey ? <span className="text-[11px] text-muted-foreground">{L(sideKey)}</span> : null}
      {sourceKey ? <span className="text-[11px] text-muted-foreground">{L(sourceKey)}</span> : null}
      {kindKey ? <span className="text-[11px] text-muted-foreground">{L(kindKey)}</span> : null}
      {/* 校准、被取代、已作废都写成脚注小字：挂徽章的话一张卡比旁边的大一圈，四段班一行排不下 */}
      {punch.weComMark === 2 ? (
        <span className="text-[11px] text-muted-foreground">· {L("App::PunchCalibrated")}</span>
      ) : null}
      {punch.superseded ? (
        <span className="text-[11px] text-muted-foreground">· {L("App::PunchSuperseded")}</span>
      ) : null}
      {punch.voided ? (
        <span className="text-[11px] text-muted-foreground">· {L("App::PunchVoided")}</span>
      ) : null}
    </li>
  );
}

/**
 * 展开后的明细：名目在左、内容在右，一项一行。
 * 用「·」串成一句的写法，审批意见、事由一长就分不清哪段是哪一项。
 */
function DetailGrid(props: { rows: [label: string, value: ReactNode][] }) {
  return (
    <dl className="grid grid-cols-[6.5em_1fr] gap-x-2.5 gap-y-[3px] text-[13px] leading-normal">
      {props.rows.map(([label, value]) => (
        <Fragment key={label}>
          <dt className="text-xs leading-[inherit] text-muted-foreground">{label}</dt>
          <dd className="min-w-0 break-words whitespace-pre-line text-foreground tabular-nums">{value}</dd>
        </Fragment>
      ))}
    </dl>
  );
}

function Meta(props: { children: ReactNode }) {
  return <p className="text-xs text-muted-foreground">{props.children}</p>;
}

/** 重叠的另一张单：类型加起止，同类重叠时光说「请假」分不清是哪张。 */
function describeOther(
  L: ReturnType<typeof useLocalization>,
  overlap: RequestOverlapDto,
  others: RequestDto[],
): string {
  const kindKey = overlap.otherKind === undefined ? undefined : REQUEST_KIND_KEYS[overlap.otherKind];
  const other = others.find((candidate) => candidate.id === overlap.otherRequestId);
  const span = other
    ? formatRequestSpan(other, (part) => (DAY_PART_KEYS[part] ? L(DAY_PART_KEYS[part]) : ""))
    : "";
  return [kindKey ? L(kindKey) : "", span].filter(Boolean).join(" ");
}

function RequestLine(props: { request: RequestDto; dayRequests: RequestDto[] }) {
  const L = useLocalization();
  const formatDuration = useHoursFormat();
  const { request } = props;
  const overlaps = request.overlaps ?? [];
  const kindKey = request.kind === undefined ? undefined : REQUEST_KIND_KEYS[request.kind];
  const leaveKey = request.leaveType === undefined ? undefined : LEAVE_TYPE_KEYS[request.leaveType];
  const statusKey = request.status === undefined ? undefined : REQUEST_STATUS_KEYS[request.status];
  const span = formatRequestSpan(request, (part) => (DAY_PART_KEYS[part] ? L(DAY_PART_KEYS[part]) : ""));
  // 多天的半天单再给出这一天覆盖的班上时段，整单起止看不出中间某天是半天还是整天
  const dayPart = formatRequestDayPart(request);
  // 申报时长是企微单据上员工填的数，不参与核算；不带名目会被读成核算结果。
  // 驳回理由是复核最要紧的一句话：企微里为什么没批，决定 HR 要不要事后认可。
  const details: [string, ReactNode][] = [
    ...(request.effectiveMinutes === undefined || request.effectiveMinutes === null
      ? []
      : [[L("App::RequestCountedOnDay"), formatDuration(request.effectiveMinutes)] as [string, ReactNode]]),
    ...(dayPart ? [[L("App::RequestOnDay"), dayPart] as [string, ReactNode]] : []),
    ...(request.statedText ? [[L("App::RequestStated"), request.statedText] as [string, ReactNode]] : []),
    ...(request.reason ? [[L("App::RequestReason"), request.reason] as [string, ReactNode]] : []),
    ...(request.approvalComment
      ? [[L("App::RequestApprovalComment"), request.approvalComment] as [string, ReactNode]]
      : []),
  ];
  return (
    <EvidenceRow
      label={L("App::DayEvidence:Request")}
      // 重叠怎么算的那一两句不用点开就要看到
      defaultOpen={overlaps.length > 0}
      summary={
        <>
          <span className="font-semibold">
            {[kindKey ? L(kindKey) : "", leaveKey ? L(leaveKey) : ""].filter(Boolean).join(" · ")}
          </span>
          <span className="tabular-nums">{span}</span>
          {statusKey !== undefined && request.status !== undefined ? (
            <Tag status={REQUEST_STATUS_TONE[request.status] ?? "neutral"}>{L(statusKey)}</Tag>
          ) : null}
          {request.manual ? <Tag status="neutral">{L("App::CorrectionManual")}</Tag> : null}
          {overlaps.length > 0 ? (
            <Tag status="warning">{L("App::RequestOverlapBadge")}</Tag>
          ) : null}
        </>
      }
    >
      {overlaps.length > 0 || details.length > 0 ? (
        <>
          {overlaps.map((overlap) => (
            <Meta key={`${overlap.otherRequestId}-${overlap.startLocal}`}>
              {L(
                overlap.counted ? "App::RequestOverlapCounted" : "App::RequestOverlapDropped",
                `${timeOfDay(overlap.startLocal)}–${timeOfDay(overlap.endLocal)}`,
                describeOther(L, overlap, props.dayRequests),
              )}
            </Meta>
          ))}
          <DetailGrid rows={details} />
        </>
      ) : null}
    </EvidenceRow>
  );
}

function CorrectionLine(props: { correction: CorrectionDto }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { correction } = props;
  const systemReason = systemRevokeReason(correction);
  const kindKey = correction.kind === undefined ? undefined : CORRECTION_KIND_KEYS[correction.kind];
  const statusKey =
    correction.status === undefined ? undefined : CORRECTION_STATUS_KEYS[correction.status];
  return (
    <EvidenceRow
      label={L("App::DayEvidence:Correction")}
      muted={correction.status === CORRECTION_STATUS.Revoked}
      summary={
        <>
          {kindKey ? <span className="font-semibold">{L(kindKey)}</span> : null}
          <span className="tabular-nums">
            {correction.dateFrom === correction.dateTo
              ? correction.dateFrom
              : `${correction.dateFrom} ~ ${correction.dateTo}`}
          </span>
          {statusKey !== undefined && correction.status !== undefined ? (
            <Tag status={CORRECTION_STATUS_TONE[correction.status] ?? "neutral"}>{L(statusKey)}</Tag>
          ) : null}
        </>
      }
    >
      <DetailGrid
        rows={[
          ...(correction.detail
            ? [[L("App::CorrectionDetail"), correction.detail] as [string, ReactNode]]
            : []),
          [L("App::CorrectionReason"), correction.reason],
          [
            L("App::CorrectionCreator"),
            `${correction.creatorName ?? "—"} · ${formatInstant(correction.creationTime, timeZone)}`,
          ],
          ...(correction.revokedReason
            ? [
                [
                  L("App::CorrectionRevokedReason"),
                  systemReason ? L("App::CorrectionRevokedBySystem", systemReason) : correction.revokedReason,
                ] as [string, ReactNode],
              ]
            : []),
        ]}
      />
    </EvidenceRow>
  );
}

/** 这天以文员表为准：列出采用的数字，并注明各段系统打卡不参与结果。 */
function ClerkDayBanner(props: { day: DayDto }) {
  const L = useLocalization();
  const formatMetric = useMetricFormat();
  if (!clerkDayCorrection(props.day)) return null;
  const figures = clerkDayFigures(props.day);
  return (
    <div className="space-y-1 rounded-lg border border-border bg-muted/50 px-3 py-2 text-sm">
      <p className="font-medium">{L("App::DayClerkAdopted")}</p>
      <p className="tabular-nums">
        {figures.length === 0
          ? L("App::DayClerkNoFigures")
          : figures.map((f) => `${L(f.key)} ${formatMetric(f.key, f.minutes)}`).join(" · ")}
      </p>
      <p className="text-muted-foreground">{L("App::DayClerkPunchesIgnored")}</p>
    </div>
  );
}

interface DayFigure {
  key: string;
  value: string;
  /** 这个数不是结论（缺卡未计、没有加班），压成 muted。 */
  soft?: boolean;
  /** 纠正改过时划掉的原算值。 */
  raw?: string;
  badge?: { status: Status; text: string };
}

/** 加班核对到哪一步；当天没有加班核对行时没有。 */
function overtimeReviewBadge(
  day: DayDto,
  L: ReturnType<typeof useLocalization>,
): { status: Status; text: string } | undefined {
  const review = day.overtimeReview;
  if (!review) return undefined;
  if (review.confirmed) {
    return review.basis == null
      ? { status: "neutral", text: L("App::OvertimeReview:NoReviewNeeded") }
      : { status: "info", text: L(BASIS_KEYS[review.basis ?? 0]) };
  }
  return {
    status: "warning",
    text: L("App::OvertimeReview:PendingState", L(COMPARISON_KEYS[review.comparison ?? 0])),
  };
}

/**
 * 这天记了多少：工时、加班、假勤，位置固定，不因为有没有异常而挪动或消失。
 * 迟到、早退、旷工是「要处理什么」，归异常那几行；这里只在纠正改过它们时才摆出来，把原算值划掉。
 */
function useDayFigures(day: DayDto, showOvertime: boolean): DayFigure[] {
  const L = useLocalization();
  const formatMetric = useMetricFormat();
  const segments = day.segments ?? [];
  const figures: DayFigure[] = [];
  const struck = (key: string, effective: number | null | undefined, raw: number | null | undefined) => {
    const differing = rawIfDiffers(effective, raw);
    return differing === null ? undefined : formatMetric(key, differing);
  };

  const work = day.totalWorkMinutes ?? 0;
  const workRaw = struck("App::DayWorkMinutes", work, day.rawFigures?.totalWorkMinutes);
  const required = segments.some(hasExpectedWindow);
  const overtime = day.overtimeMinutes ?? 0;
  // 出勤工时整天记成加班的日子（如周六），工时本来就是 0；再摆一个「—」读起来像没算
  const workIsOvertime = work <= 0 && overtime > 0 && Boolean(day.overtimeDetail?.wholeDay);
  if ((required && !workIsOvertime) || work > 0 || workRaw) {
    const state = workFigureState(day);
    figures.push({
      key: "App::DayWorkMinutes",
      value:
        state === "unknown"
          ? L("App::DayWorkUnknownOnMissingPunch")
          : formatMetric("App::DayWorkMinutes", work),
      soft: state === "unknown" || work <= 0,
      raw: workRaw,
      badge:
        state === "countedDespiteMissing"
          ? { status: "neutral", text: L("App::DayWorkCountedDespiteMissing") }
          : undefined,
    });
  }

  if (showOvertime && (required || overtime > 0)) {
    figures.push({
      key: "App::DayOvertimeMinutes",
      value: formatMetric("App::DayOvertimeMinutes", overtime),
      soft: overtime <= 0,
      raw: struck("App::DayOvertimeMinutes", overtime, day.rawFigures?.overtimeMinutes),
      badge: overtime > 0 ? overtimeReviewBadge(day, L) : undefined,
    });
  }

  for (const [key, minutes] of [
    ["App::DayLeaveMinutes", day.leaveMinutes],
    ["App::DayOutingMinutes", day.outingMinutes],
    ["App::DayBusinessTripMinutes", day.businessTripMinutes],
  ] as const) {
    if ((minutes ?? 0) > 0) figures.push({ key, value: formatMetric(key, minutes) });
  }

  for (const metric of CORRECTED_METRICS) {
    if (metric.key === "App::DayWorkMinutes") continue;
    const raw = struck(metric.key, metric.effective(day), metric.raw(day));
    if (raw) {
      figures.push({ key: metric.key, value: formatMetric(metric.key, metric.effective(day)), raw });
    }
  }
  return figures;
}

function DayResults(props: { day: DayDto; showOvertime: boolean }) {
  const L = useLocalization();
  const figures = useDayFigures(props.day, props.showOvertime);
  if (figures.length === 0) return null;
  return (
    <dl className="flex flex-wrap items-end gap-x-7 gap-y-2">
      {figures.map((figure) => (
        <div key={figure.key} className="space-y-0.5">
          <dt className="flex items-center gap-1.5 text-[11px] whitespace-nowrap text-muted-foreground">
            {L(figure.key)}
            {figure.badge ? <Tag status={figure.badge.status}>{figure.badge.text}</Tag> : null}
          </dt>
          <dd className="flex items-baseline gap-2">
            <span
              className={cn(
                "text-[22px] leading-tight font-semibold whitespace-nowrap tabular-nums",
                figure.soft ? "font-normal text-muted-foreground" : undefined,
              )}
            >
              {figure.value}
            </span>
            {figure.raw ? (
              <span className="text-xs text-muted-foreground line-through tabular-nums">
                {figure.raw}
              </span>
            ) : null}
          </dd>
        </div>
      ))}
    </dl>
  );
}

export const TONE_BAND: Record<Status, string> = {
  success: "border-status-success/30 bg-status-success/10",
  info: "border-status-info/30 bg-status-info/10",
  warning: "border-status-warning/30 bg-status-warning/10",
  error: "border-status-error/30 bg-status-error/10",
  neutral: "border-border bg-muted/50",
};

export const TONE_TEXT: Record<Status, string> = {
  success: "text-status-success",
  info: "text-status-info",
  warning: "text-status-warning",
  error: "text-status-error",
  neutral: "text-foreground",
};

const ISSUE_FLAG_KEYS: Record<DayIssue["kind"], string> = {
  shiftMismatch: "App::IssueFlag:ShiftMismatch",
  late: "App::IssueFlag:Late",
  earlyLeave: "App::IssueFlag:EarlyLeave",
  missingCheckIn: "App::IssueFlag:MissingCheckIn",
  missingCheckOut: "App::IssueFlag:MissingCheckOut",
  absent: "App::IssueFlag:Absent",
};

/** 每项异常最对症的那个纠正。旷工先摆补假勤单：能补单就先补，豁免是兜底。 */
const ISSUE_ACTIONS: Record<
  Exclude<DayIssue["kind"], "shiftMismatch">,
  { kind: number; labelKey: string; punchSide?: string }
> = {
  late: { kind: CORRECTION_KIND.ExcuseDay, labelKey: "App::DayIssueAct:ExcuseLate" },
  earlyLeave: { kind: CORRECTION_KIND.ExcuseDay, labelKey: "App::DayIssueAct:ExcuseEarlyLeave" },
  missingCheckIn: { kind: CORRECTION_KIND.AddPunch, labelKey: "App::DayIssueAct:AddCheckIn", punchSide: "0" },
  missingCheckOut: { kind: CORRECTION_KIND.AddPunch, labelKey: "App::DayIssueAct:AddCheckOut", punchSide: "1" },
  absent: { kind: CORRECTION_KIND.AddRequest, labelKey: "App::CorrectionKind:AddRequest" },
};

/** 没有异常的天，状态那一行写什么。 */
function quietStatusKey(day: DayDto): string {
  const segments = day.segments ?? [];
  if (segments.length === 0) {
    const key = noSegmentsReasonKey(day, DAY_KIND_KEYS, CALCULATED_REASON_KEYS) ?? "App::ReviewWhyNoShift";
    // 全勤推定的说明在头部已经露出过一次，这里不再重复同一句话
    return key === "App::DayPresumedPresent" ? "App::DaySeverity:Ok" : key;
  }
  // 整天被已通过的假勤盖满时应到应走是零宽，一分钟出勤都不要求
  return segments.some(hasExpectedWindow) ? "App::DaySeverity:Ok" : "App::DayNoAttendanceRequired";
}

function issueDetail(
  issue: DayIssue,
  day: DayDto,
  L: ReturnType<typeof useLocalization>,
): string | null {
  const expected = timeOfDay(issue.expectedLocal);
  const actual = timeOfDay(issue.actualLocal);
  switch (issue.kind) {
    case "late":
      return expected && actual ? L("App::DayIssueDetail:Late", expected, actual) : null;
    case "earlyLeave":
      return expected && actual ? L("App::DayIssueDetail:EarlyLeave", expected, actual) : null;
    case "missingCheckIn":
      return expected ? L("App::DayIssueDetail:MissingCheckIn", expected) : null;
    case "missingCheckOut":
      return expected ? L("App::DayIssueDetail:MissingCheckOut", expected) : null;
    case "absent":
      return (day.punches ?? []).some((punch) => !punch.voided) ? null : L("App::DayAbsentNoPunch");
    default:
      return null;
  }
}

/** 结论带里「没排班有打卡」那一行：待处理带【不用改】【排上班】，已核对写原因与谁标的、带【撤回】。按钮按权限只隐藏。 */
function OffScheduleVerdictRow(props: { day: DayDto; actions: ScheduleAnomalyActions }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { day, actions } = props;
  const review = day.offSchedule?.review;
  const kindKey = day.kind === undefined ? undefined : DAY_KIND_KEYS[day.kind];
  const detail = review
    ? [
        L("App::OffScheduleDay:Reviewed"),
        L(OFF_SCHEDULE_REASON_KEYS[review.reason ?? 0] ?? ""),
        review.note,
        [review.reviewerName, formatInstant(review.reviewedAt, timeZone)].filter(Boolean).join(" "),
      ]
        .filter(Boolean)
        .join(" · ")
    : L("App::OffScheduleVerdict:Detail", kindKey ? L(kindKey) : L("App::OffSchedule:NoSchedule"));
  return (
    <li className="flex flex-wrap items-center gap-x-3 gap-y-1 py-1.5 pr-1.5 pl-3">
      <span
        className={cn(
          "min-w-[6.5em] text-[14px] font-semibold",
          review ? "text-muted-foreground" : "text-status-warning",
        )}
      >
        {L("App::OffScheduleMark:Pending")}
      </span>
      <span className="min-w-0 flex-1 text-xs text-muted-foreground tabular-nums">{detail}</span>
      <span className="ml-auto flex shrink-0 items-center gap-1.5">
        {review ? (
          actions.canReview ? (
            <Button
              type="button"
              variant="ghost"
              size="sm"
              disabled={actions.revoking}
              onClick={() => void actions.revoke(day.date ?? "")}
            >
              {L("App::OffScheduleDay:Revoke")}
            </Button>
          ) : null
        ) : (
          <>
            {actions.canReview ? (
              <Button type="button" variant="outline" size="sm" onClick={() => actions.review([day])}>
                {L("App::OffScheduleDay:NoChange")}
              </Button>
            ) : null}
            {actions.canSchedule ? (
              <Button type="button" variant="outline" size="sm" onClick={() => actions.schedule([day])}>
                {L("App::OffScheduleDay:Schedule")}
              </Button>
            ) : null}
          </>
        )}
      </span>
    </li>
  );
}

/**
 * 一天的结论带，分三层，各答各的问题、互不替代：
 * 状态（这天有没有事）、结果数字（记进月报的是多少）、异常（要处理什么，一项一行各带动作）。
 * 把异常和工时并成一句的写法，一有异常工时与加班就像被挤掉了。
 */
function DayVerdict(props: {
  day: DayDto;
  showOvertime: boolean;
  issueAction: (issue: DayIssue) => ReactNode;
  /** 排班异常在结论带里占一行，带它自己的动作；`schedulePending` 时计入要处理的项数。 */
  scheduleRow?: ReactNode;
  schedulePending?: boolean;
  footer?: ReactNode;
}) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const { day } = props;
  const issues = dayIssues(day);
  const tone = SEVERITY_TONE[daySeverity(day)];
  const reviewState = dayReviewState(day);
  return (
    <div className={cn("space-y-2.5 rounded-lg border px-3.5 py-3", TONE_BAND[tone])}>
      <div className="flex flex-wrap items-center gap-1.5">
        <span className={cn("text-[15px] leading-tight font-semibold", TONE_TEXT[tone])}>
          {issues.length > 0
            ? L("App::DayIssueCount", issues.length + (props.schedulePending ? 1 : 0))
            : props.schedulePending
              ? L("App::DayScheduleAnomalyCount", 1)
              : L(quietStatusKey(day))}
        </span>
        {reviewState === "corrected" ? (
          <Tag status="success">{L("App::DayCorrected")}</Tag>
        ) : null}
        {reviewState === "confirmed" ? (
          <Tag status="info">{L("App::DayConfirmed")}</Tag>
        ) : null}
      </div>

      <DayResults day={day} showOvertime={props.showOvertime} />

      {issues.length > 0 || props.scheduleRow ? (
        <ul className="divide-y divide-border overflow-hidden rounded-md border border-border bg-card">
          {issues.map((issue, order) => {
            const detail = issueDetail(issue, day, L);
            return (
              <li
                // 同一种异常可以落在两段上，光用 kind 当 key 会撞
                key={`${issue.kind}-${order}`}
                className="flex flex-wrap items-center gap-x-3 gap-y-1 py-1.5 pr-1.5 pl-3"
              >
                <span className={cn("min-w-[6.5em] text-[14px] font-semibold tabular-nums", TONE_TEXT[tone])}>
                  {L(ISSUE_FLAG_KEYS[issue.kind])}
                  {issue.minutes ? ` ${formatDuration(issue.minutes)}` : ""}
                </span>
                {detail ? (
                  <span className="min-w-0 flex-1 text-xs text-muted-foreground tabular-nums">{detail}</span>
                ) : null}
                <span className="ml-auto flex shrink-0 items-center gap-1.5">{props.issueAction(issue)}</span>
              </li>
            );
          })}
          {props.scheduleRow}
        </ul>
      ) : null}

      <WeComNoRecordNote day={day} />
      <FoldedVerdicts day={day} />
      {props.footer}
    </div>
  );
}

/** 企微没有这一天日报的说明。只有未写入的卡时不写原因：这天没判企微无记录，卡只是对账线索。 */
function WeComNoRecordNote(props: { day: DayDto }) {
  const L = useLocalization();
  const { day } = props;
  const times = day.unwrittenPunchTimesLocal ?? [];
  if (!day.weComNoRecord && times.length === 0) return null;
  return (
    <div className="space-y-1 rounded-md border border-border bg-card px-3 py-2 text-xs text-muted-foreground">
      {day.weComNoRecord ? (
        <p>{L("App::WeComNoRecord:DayHint", day.weComNoRecord.previousRuleName || "—")}</p>
      ) : null}
      <p className="tabular-nums">
        {L("App::WeComNoRecord:DayUnwritten", unwrittenTimes(day.date ?? "", times) || "—")}
      </p>
    </div>
  );
}

/**
 * 判罚被折算进旷工时的说明。旷工是凭空冒出来的一项，迟到那格却是 0，
 * 不写出来最像的解释是「系统算漏了」。
 *
 * 只说折算前多少分钟折进了旷工，不提门槛：阶梯是考勤组配置，前端手上没有，
 * 在这里写一个数就是在界面上造第二个事实来源。
 */
function FoldedVerdicts(props: { day: DayDto }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const folded = foldedVerdicts(props.day);
  if (folded.length === 0) return null;
  return (
    <ul className="space-y-1">
      {folded.map((item) => (
        <li key={`${item.index}-${item.kind}`} className="text-xs text-muted-foreground">
          {L(
            item.kind === "late"
              ? "App::ReviewLateFoldedIntoAbsence"
              : "App::ReviewEarlyLeaveFoldedIntoAbsence",
            formatDuration(item.minutes),
          )}
        </li>
      ))}
    </ul>
  );
}

function PreviewTable(props: { preview: PreviewDto }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const days = props.preview.days ?? [];
  if (days.length === 0) return <Empty>{L("App::CorrectionPreviewEmpty")}</Empty>;
  const changed = days.filter((row) => row.changed);
  return (
    <div className="space-y-2">
      <p className="text-xs text-muted-foreground">
        {L("App::CorrectionPreviewChangedDays")} {changed.length} / {days.length}
      </p>
      {/* 只列会变的天：整月纠正里不变的那些行占满屏幕，反而看不出改了什么 */}
      <div className="max-h-56 overflow-y-auto rounded-md border border-border">
        <div className="grid grid-cols-[auto_1fr_1fr] text-sm">
          <div className="bg-muted/40 px-2 py-1.5 text-xs text-muted-foreground">
            {L("App::DayDate")}
          </div>
          <div className="bg-muted/40 px-2 py-1.5 text-xs text-muted-foreground">
            {L("App::CorrectionBefore")}
          </div>
          <div className="bg-muted/40 px-2 py-1.5 text-xs text-muted-foreground">
            {L("App::CorrectionAfter")}
          </div>
          {changed.map((row) => (
            <Fragment key={row.date}>
              <div className="border-t border-border px-2 py-1.5 tabular-nums">{row.date}</div>
              <div className="border-t border-border px-2 py-1.5 text-muted-foreground line-through tabular-nums">
                {previewCell(row.before, formatDuration, L)}
              </div>
              <div className="border-t border-border px-2 py-1.5 tabular-nums">
                {previewCell(row.after, formatDuration, L)}
              </div>
            </Fragment>
          ))}
        </div>
      </div>
    </div>
  );
}

/** 一格里写清这天的结论：有异常时写标志与分钟，没有就写「正常」。 */
function previewCell(
  figures: DayFiguresDto | undefined,
  formatDuration: (minutes: number | null | undefined) => string,
  L: (key: string) => string,
): string {
  const flags = issueFlagKeys(figures?.issueFlags);
  if (flags.length === 0) return L("App::DaySeverity:Ok");
  const minutes = (figures?.absentMinutes ?? 0) || (figures?.lateMinutes ?? 0);
  const label = flags.map((key) => L(key)).join(" ");
  return minutes > 0 ? `${label} ${formatDuration(minutes)}` : label;
}

/**
 * 豁免的应用区间：默认起止都是当天，改成区间即一次落 N 天。
 *
 * 勾选的判定来自当天，落到区间里其余天时只有真带着这条标志的天会变，所以要把天数写出来——
 * 「一次落三十天」和「只落这一天」的账面差别很大，点确认之前必须看得见。
 */
function ExcuseRange(props: {
  dateFrom: string;
  dateTo: string;
  onChange: (patch: Partial<CorrectionFormValues>) => void;
}) {
  const L = useLocalization();
  const days = rangeDayCount(props.dateFrom, props.dateTo);
  return (
    <div className="space-y-2">
      <Label htmlFor="correction-excuse-from">{L("App::CorrectionExcuseRange")}</Label>
      <div className="grid grid-cols-2 gap-3">
        <DatePicker
          id="correction-excuse-from"
          value={parseIso(props.dateFrom, ISO_DATE)}
          onChange={(date) => props.onChange({ dateFrom: formatIso(date, ISO_DATE) })}
        />
        <DatePicker
          id="correction-excuse-to"
          value={parseIso(props.dateTo, ISO_DATE)}
          onChange={(date) => props.onChange({ dateTo: formatIso(date, ISO_DATE) })}
        />
      </div>
      <p className="text-xs text-muted-foreground">
        {days > 0
          ? L("App::CorrectionExcuseRangeDays", days)
          : L("App::CorrectionDateRangeInvalid")}
      </p>
    </div>
  );
}

/** 一个起止端点：日期在左、时刻或上下午在右，两行叠起来就是「从…到…」。 */
function RequestEndpoint(props: {
  idPrefix: string;
  label: string;
  date: string;
  onDate: (value: string) => void;
  halfDay: boolean;
  time: string;
  onTime: (value: string) => void;
  part: string;
  onPart: (value: string) => void;
}) {
  const L = useLocalization();
  return (
    <div className="space-y-2">
      <Label htmlFor={`${props.idPrefix}-date`}>{props.label}</Label>
      <div className="grid grid-cols-2 gap-3">
        <DatePicker
          id={`${props.idPrefix}-date`}
          value={parseIso(props.date, ISO_DATE)}
          onChange={(date) => props.onDate(formatIso(date, ISO_DATE))}
        />
        {props.halfDay ? (
          <Select value={props.part} onValueChange={props.onPart}>
            <SelectTrigger id={`${props.idPrefix}-part`} className="w-full">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {Object.entries(DAY_PART_KEYS).map(([value, key]) => (
                <SelectItem key={value} value={value}>
                  {L(key)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        ) : (
          <TimeInput
            id={`${props.idPrefix}-time`}
            value={props.time}
            onChange={props.onTime}
          />
        )}
      </div>
    </div>
  );
}

/** 时长由预览按考勤组口径预填，但线下批的假可能是另一个口径，HR 要能改。 */
/** 1.25 天读作「1 天 2 小时」。基数由合计分钟数除以天数反推，各天班次不等长时是个均值，够用来读。 */
function plainDuration(days: number, totalMinutes: number): { days: number; hours: number } | null {
  if (days < 1 || totalMinutes <= 0) return null;
  const whole = Math.floor(days);
  const hours = Math.round((totalMinutes - (whole * totalMinutes) / days) / 60);
  return hours > 0 ? { days: whole, hours } : null;
}

function StatedDuration(props: {
  duration: string;
  unit: string;
  pending: boolean;
  suggestedDays: number | undefined;
  totalMinutes: number | undefined;
  onChange: (patch: { statedDuration?: string; statedUnit?: string }) => void;
}) {
  const L = useLocalization();
  const plain =
    Number(props.unit) === DURATION_UNIT.Days && props.suggestedDays !== undefined
      ? plainDuration(props.suggestedDays, props.totalMinutes ?? 0)
      : null;
  return (
    <div className="grid grid-cols-2 gap-3">
      <div className="space-y-2">
        <Label
          htmlFor="correction-stated-duration"
          className="flex items-center gap-1.5 whitespace-nowrap"
        >
          {L("App::CorrectionTotalDuration")}
          {props.pending ? <Loader2 width={12} height={12} className="animate-spin" /> : null}
        </Label>
        <Input
          id="correction-stated-duration"
          inputMode="decimal"
          value={props.duration}
          onChange={(event) => props.onChange({ statedDuration: event.target.value })}
        />
        {plain ? (
          <p className="text-xs text-muted-foreground">
            {L("App::CorrectionDurationPlain", plain.days, plain.hours)}
          </p>
        ) : null}
      </div>
      <div className="space-y-2">
        <Label htmlFor="correction-stated-unit">{L("App::DurationUnit")}</Label>
        <Select value={props.unit} onValueChange={(value) => props.onChange({ statedUnit: value })}>
          <SelectTrigger id="correction-stated-unit" className="w-full">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {Object.entries(DURATION_UNIT_KEYS).map(([value, key]) => (
              <SelectItem key={value} value={value}>
                {L(key)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>
    </div>
  );
}

function KindField(props: {
  values: CorrectionFormValues;
  day: DayDto;
  onChange: (patch: Partial<CorrectionFormValues>) => void;
  /** 预览还在跑时，时长输入框旁转一个圈，告诉 HR 这个数字要变。 */
  durationPending: boolean;
  suggestedDays: number | undefined;
  totalMinutes: number | undefined;
  /** 区间豁免旁边那条「登记离职日期」的入口；不满足护栏条件时为空。 */
  leaveDateEntry: ReactNode;
}) {
  const L = useLocalization();
  const { values, day } = props;
  const kind = Number(values.kind);

  if (kind === CORRECTION_KIND.AddPunch) {
    return (
      <div className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <div className="space-y-2">
            <Label htmlFor="correction-punch-time">{L("App::CorrectionPunchTime")}</Label>
            <TimeInput
              id="correction-punch-time"
              value={values.punchTime}
              onChange={(value) => props.onChange({ punchTime: value })}
            />
          </div>
          <div className="space-y-2">
            <Label htmlFor="correction-punch-kind">{L("App::PunchKind")}</Label>
            <Select
              value={values.punchKind}
              onValueChange={(value) => props.onChange({ punchKind: value })}
            >
              <SelectTrigger id="correction-punch-kind" className="w-full">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {Object.entries(PUNCH_KIND_KEYS).map(([value, key]) => (
                  <SelectItem key={value} value={value}>
                    {L(key)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
        </div>
        <div className="space-y-2">
          <Label id="correction-punch-side-label" className="flex items-center gap-1.5">
            {L("App::CorrectionPunchSide")}
            <Hint>{L("App::CorrectionPunchSideHint")}</Hint>
          </Label>
          {/* 单选可以取消：不选是合法状态，这张卡就不参与按打卡匹配班次 */}
          <ToggleGroup
            type="single"
            variant="outline"
            size="sm"
            spacing={1}
            aria-labelledby="correction-punch-side-label"
            value={values.punchSide}
            onValueChange={(value) => props.onChange({ punchSide: value })}
          >
            <ToggleGroupItem value="0">{L("App::PunchType:CheckIn")}</ToggleGroupItem>
            <ToggleGroupItem value="1">{L("App::PunchType:CheckOut")}</ToggleGroupItem>
          </ToggleGroup>
        </div>
        <div className="flex items-center gap-2">
          <Checkbox
            id="correction-count-as-makeup"
            checked={values.countAsMakeup}
            onCheckedChange={(checked) => props.onChange({ countAsMakeup: checked === true })}
          />
          <Label htmlFor="correction-count-as-makeup">{L("App::CorrectionCountAsMakeup")}</Label>
          <Hint>{L("App::CorrectionCountAsMakeupHint")}</Hint>
        </div>
      </div>
    );
  }

  if (kind === CORRECTION_KIND.VoidPunch) {
    // Radix 的 Select 不收空串值；没有 id 的卡也选不出去，一并滤掉
    const punches = (day.punches ?? []).filter((punch) => !punch.voided && punch.id);
    if (punches.length === 0) return <Empty>{L("App::CorrectionNoPunchToVoid")}</Empty>;
    return (
      <div className="space-y-2">
        <Label htmlFor="correction-target-punch">{L("App::CorrectionTargetPunch")}</Label>
        <Select
          value={values.punchId}
          onValueChange={(value) => props.onChange({ punchId: value })}
        >
          <SelectTrigger id="correction-target-punch" className="w-full">
            <SelectValue placeholder={L("App::CorrectionTargetPunch")} />
          </SelectTrigger>
          <SelectContent>
            {punches.map((punch) => (
              <SelectItem key={punch.id} value={punch.id as string}>
                {timeOfDay(punch.atLocal)}
                {punchSourceKey(punch) ? ` · ${L(punchSourceKey(punch) as string)}` : ""}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>
    );
  }

  if (kind === CORRECTION_KIND.AddRequest) {
    const halfDay = isHalfDayRequest(values);
    const isLeave = Number(values.requestKind) === REQUEST_KIND.Leave;
    return (
      <div className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <div className="space-y-2">
            <Label htmlFor="correction-request-kind">{L("App::RequestKind")}</Label>
            <Select
              value={values.requestKind}
              onValueChange={(value) => props.onChange({ requestKind: value })}
            >
              <SelectTrigger id="correction-request-kind" className="w-full">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {Object.entries(REQUEST_KIND_KEYS).map(([value, key]) => (
                  <SelectItem key={value} value={value}>
                    {L(key)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          {isLeave ? (
            <div className="space-y-2">
              <Label htmlFor="correction-leave-type">{L("App::LeaveType")}</Label>
              <Select
                value={values.leaveType}
                onValueChange={(value) => props.onChange({ leaveType: value })}
              >
                <SelectTrigger id="correction-leave-type" className="w-full">
                  <SelectValue placeholder={L("App::LeaveType")} />
                </SelectTrigger>
                <SelectContent>
                  {Object.entries(LEAVE_TYPE_KEYS).map(([value, key]) => (
                    <SelectItem key={value} value={value}>
                      {L(key)}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          ) : null}
        </div>

        {/* 起止各占一行、日期与时刻并排：HR 脑子里只有「从什么时候到什么时候」这一件事 */}
        <RequestEndpoint
          idPrefix="correction-start"
          label={L("App::CorrectionStart")}
          date={values.dateFrom}
          onDate={(value) => props.onChange({ dateFrom: value })}
          halfDay={halfDay}
          time={values.startTime}
          onTime={(value) => props.onChange({ startTime: value })}
          part={values.startPart}
          onPart={(value) => props.onChange({ startPart: value })}
        />
        <RequestEndpoint
          idPrefix="correction-end"
          label={L("App::CorrectionEnd")}
          date={values.dateTo}
          onDate={(value) => props.onChange({ dateTo: value })}
          halfDay={halfDay}
          time={values.endTime}
          onTime={(value) => props.onChange({ endTime: value })}
          part={values.endPart}
          onPart={(value) => props.onChange({ endPart: value })}
        />

        {/* 外出只存起止时刻、出差只存上下午，是模型定死的；只有请假两种都收 */}
        {canChooseGranularity(values) ? (
          <div className="space-y-1">
            <Label className="flex items-center gap-2 text-sm font-normal">
              <Checkbox
                checked={halfDay}
                onCheckedChange={(checked) =>
                  props.onChange({
                    granularity: String(checked ? GRANULARITY.HalfDay : GRANULARITY.Hourly),
                  })
                }
              />
              {L("App::CorrectionByHalfDay")}
            </Label>
            {halfDay ? (
              <p className="text-xs text-muted-foreground">{L("App::CorrectionHalfDayHint")}</p>
            ) : null}
          </div>
        ) : null}

        <StatedDuration
          duration={values.statedDuration}
          unit={values.statedUnit}
          pending={props.durationPending}
          suggestedDays={props.suggestedDays}
          totalMinutes={props.totalMinutes}
          onChange={props.onChange}
        />
      </div>
    );
  }

  // 只列这天真带着的判定：勾一个本就为零的标志不会有任何变化，摆出来只会让人以为勾了有用
  const present = EXCUSABLE_FLAGS.filter(([bit]) => ((day.issueFlags ?? 0) & bit) !== 0);
  if (present.length === 0) return <Empty>{L("App::CorrectionNoFlagsToExcuse")}</Empty>;
  const allBits = present.reduce((mask, [bit]) => mask | bit, 0);
  const allExcused = values.excusedFlags === allBits;
  return (
    <div className="space-y-2">
      <Label>{L("App::CorrectionExcusedFlags")}</Label>
      <div className="flex flex-wrap gap-x-4 gap-y-2">
        {present.map(([bit, key]) => (
          <Label key={key} className="flex items-center gap-2 text-sm font-normal">
            <Checkbox
              checked={(values.excusedFlags & bit) !== 0}
              onCheckedChange={(checked) =>
                props.onChange({
                  excusedFlags: checked
                    ? values.excusedFlags | bit
                    : values.excusedFlags & ~bit,
                })
              }
            />
            {L(key)}
          </Label>
        ))}
      </div>
      <Button
        type="button"
        variant="outline"
        size="sm"
        onClick={() => props.onChange({ excusedFlags: allExcused ? 0 : allBits })}
      >
        {L(allExcused ? "App::CorrectionClearFlags" : "App::CorrectionExcuseWholeDay")}
      </Button>
      <ExcuseRange
        dateFrom={values.dateFrom}
        dateTo={values.dateTo}
        onChange={props.onChange}
      />
      {props.leaveDateEntry}
    </div>
  );
}


/** 一天的系统证据：排班对打卡、打卡、加班怎么算的、考勤组、申请、已有纠正。复核抽屉与一线核对抽屉共用。 */
export function DayEvidence(props: {
  day: DayDto;
  showOvertime?: boolean;
  /** 调用方自己在上面摆了结论带时，这里不再重复一遍数字。 */
  hideResults?: boolean;
  /** 调用方自己摆了应到应走表（如带加班列）时不再摆一遍。 */
  hidePlan?: boolean;
}) {
  const L = useLocalization();
  const { day } = props;
  const existing = day.corrections ?? [];
  const requests = day.requestDetails ?? [];
  const punches = day.punches ?? [];
  const nearby = day.nearbyPunches ?? [];
  // 缺卡、旷工的天，邻近的卡是「是不是打到隔壁那天去了」的直接线索，默认摊开；其余日子它只是噪声
  const nearbyRelevant =
    hasMissingPunch(day) || ((day.issueFlags ?? 0) & ISSUE_FLAG.Absent) !== 0;
  return (
    <section className="space-y-3">
      {props.hideResults ? null : (
        <>
          <SectionTitle>{L("App::CorrectionEvidence")}</SectionTitle>
          <DayResults day={day} showOvertime={props.showOvertime ?? false} />
          <FoldedVerdicts day={day} />
        </>
      )}

      {/* 排班对打卡是这天的主证，自带行头，不再套一层标题 */}
      {props.hidePlan ? null : <PlanVsActual day={day} omitWhenEmpty={props.hideResults} />}

      <div className="divide-y divide-border overflow-hidden rounded-lg border border-border bg-card">
        {punches.length > 0 ? (
          <div className="flex items-center gap-2.5 px-3 py-2">
            <EvidenceLabel label={L("App::DayEvidence:Punches")} count={punches.length} />
            <ul className="flex min-w-0 flex-1 flex-wrap gap-1.5">
              {punches.map((punch) => (
                <PunchChip key={punch.id} punch={punch} />
              ))}
            </ul>
          </div>
        ) : null}

        {/* 不在这天窗口里的卡核算不用，列出来让 HR 自己判断是否该归到这天（如夜班下班卡晚于窗口末端） */}
        {nearby.length > 0 ? (
          <EvidenceRow
            label={L("App::DayEvidence:Nearby")}
            summary={L("App::DayNearbyUnused", nearby.length)}
            openSummary={L("App::CorrectionNearbyPunches")}
            defaultOpen={nearbyRelevant}
          >
            <ul className="flex flex-wrap gap-1.5">
              {nearby.map((punch) => (
                <PunchChip key={punch.id} punch={punch} withDate />
              ))}
            </ul>
          </EvidenceRow>
        ) : null}

        <OvertimeRow day={day} />
        <EvidenceRows
          items={approvedFirst(requests).map((request) => (
            <RequestLine key={request.id} request={request} dayRequests={requests} />
          ))}
        />
        <EvidenceRows
          items={existing.map((correction) => (
            <CorrectionLine key={correction.id} correction={correction} />
          ))}
        />
        <GroupsRow day={day} />
      </div>
    </section>
  );
}

export interface ReviewSheetProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  day: DayDto;
  employeeId: string;
  /** 抽屉与日历同时开着，标题下要认得出改的是谁 */
  employeeName?: string;
  periodCode: string;
  /**
   * 这个人本周期一次卡也没有、又还没登记离职日期。
   *
   * 区间豁免的账面结果是「排了班、旷工、被豁免」，应出勤会一直虚高；它足够好用，会被
   * 当成登记离职日期的替代品。功能给，但把更对症的那个选项摆在旁边。
   */
  suggestLeaveDate?: boolean;
  /** 这个人这个月要不要摆出「加班」，口径见 `periodShowsOvertime`。 */
  showOvertime?: boolean;
  /** 个人视图里的排班异常动作；没有打卡查看权限时不传，结论带里就没有排班异常这一行。 */
  scheduleAnomalies?: ScheduleAnomalyActions;
  /** 这一天的加班打卡块（个人页传入）；与上面的加班结论分开摆。 */
  overtimeMachine?: ReactNode;
}

/** 一天的复核：上半部是证据（排班、卡、申请、原算与生效、已有纠正），下半部是新建纠正的表单。 */
export function ReviewSheet(props: ReviewSheetProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { day, employeeId, periodCode } = props;
  const followRecalculation = useFollowRecalculation(periodCode, employeeId);
  const date = day.date ?? "";

  const segments = day.segments ?? [];
  // 预填取应到应走：弹性班的名义区间是外包络，预填出来是 10.5 小时。
  // 零宽（整天被假勤盖满）时退回名义区间——预填一个零长区间比预填一个偏宽的更难用
  const first = segments[0];
  const last = segments[segments.length - 1];
  const shift = {
    start: timeOfDay(
      first && hasExpectedWindow(first) ? first.expectedStartLocal : first?.plannedStartLocal,
    ),
    end: timeOfDay(last && hasExpectedWindow(last) ? last.expectedEndLocal : last?.plannedEndLocal),
  };
  const [values, setValues] = useState<CorrectionFormValues>(() =>
    emptyCorrectionForm(date, shift),
  );
  const [files, setFiles] = useState<File[]>([]);
  const [preview, setPreview] = useState<PreviewDto | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [registeringLeaveDate, setRegisteringLeaveDate] = useState(false);
  const [confirming, setConfirming] = useState(false);
  // 表单默认收着：多数天进来只是看一眼，整张表单摊着等于每天都在催人纠正
  const [formOpen, setFormOpen] = useState(false);
  const formRef = useRef<HTMLFormElement>(null);
  useEffect(() => {
    if (formOpen) formRef.current?.scrollIntoView({ block: "nearest" });
  }, [formOpen]);

  const previewMutation = usePostApiAttendanceCorrectionsPreview();
  const createMutation = usePostApiAttendanceCorrections();
  const previewAsync = previewMutation.mutateAsync;

  // HR 自己改过时长之后，预览不再回填：线下批的口径未必等于我们算出来的
  const [durationEdited, setDurationEdited] = useState(false);

  const patch = (next: Partial<CorrectionFormValues>) => {
    setValues((current) => ({ ...current, ...next }));
    if (next.statedDuration !== undefined || next.statedUnit !== undefined) setDurationEdited(true);
    // 表单一改，上一次的预览就对不上了：留着会让人以为确认提交的是屏幕上这份结果。
    setPreview(null);
  };

  // 时长要按这个人考勤组的假勤口径算，只有后端干跑得出来；载荷一齐就自动跑一次，
  // 不等 HR 写完理由，也不等他点「预览」。
  // 理由与时长本身都不影响干跑结果，排除在键外，否则回填和敲理由都会再发一次预览
  const draftKey = JSON.stringify({
    ...toCreateCorrectionDto(employeeId, date, values),
    reason: "",
    statedDuration: undefined,
    statedUnit: undefined,
  });
  const canAutoPreview =
    formOpen &&
    Number(values.kind) === CORRECTION_KIND.AddRequest && payloadErrors(values).length === 0;
  useEffect(() => {
    if (!canAutoPreview) return;
    const timer = setTimeout(() => {
      previewAsync({ data: JSON.parse(draftKey) as CreateCorrectionDto })
        .then((result) => {
          setPreview(result);
          if (durationEdited || result.suggestedDuration === undefined) return;
          setValues((current) => ({
            ...current,
            statedDuration: String(result.suggestedDuration),
            statedUnit: String(result.suggestedUnit ?? DURATION_UNIT.Hours),
          }));
        })
        .catch(() => setPreview(null));
    }, AUTO_PREVIEW_DELAY_MS);
    return () => clearTimeout(timer);
  }, [canAutoPreview, draftKey, durationEdited, previewAsync]);

  const attachmentIssues = validateAttachments(files);

  const validate = (): boolean => {
    const found = [
      ...correctionErrors(values).map((key) => L(key)),
      ...attachmentIssues.map((issue) =>
        issue.fileName ? `${L(issue.key)} ${issue.fileName}` : L(issue.key),
      ),
    ];
    setErrors(found);
    return found.length === 0;
  };

  const runPreview = async () => {
    if (!validate()) return;
    try {
      const result = await previewMutation.mutateAsync({
        data: toCreateCorrectionDto(employeeId, date, values),
      });
      setPreview(result);
    } catch (error) {
      showError(error);
    }
  };

  const submit = async () => {
    if (!validate()) return;
    try {
      await followRecalculation("App::CorrectionCreatedRecalculating", () =>
        createMutation.mutateAsync({
          data: toCreateCorrectionBody(toCreateCorrectionDto(employeeId, date, values), files),
        }),
      );
      await queryClient.invalidateQueries({
        queryKey: getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(periodCode, employeeId),
      });
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceCorrectionsQueryKey() });
      props.onOpenChange(false);
    } catch (error) {
      // 封账拒绝里带着具体是哪个周期封了账，落到表单上才指得出要改哪一段；
      // 只弹一句通用失败等于让 HR 自己试边界
      const messages = abpErrorToFieldErrors(error).map((item) => item.message);
      if (messages.length > 0) setErrors(messages);
      else showError(error);
    }
  };

  const pending = createMutation.isPending;
  const confirmable = canConfirmDay(day);
  const shiftMismatch = ((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) !== 0;

  const openForm = (next: Partial<CorrectionFormValues>) => {
    patch(next);
    setFormOpen(true);
  };

  // 每项异常带它自己的那个动作：补卡预选方向，豁免只勾这一项，其余几项不动
  const issueAction = (issue: DayIssue): ReactNode => {
    if (issue.kind === "shiftMismatch") {
      return confirmable ? (
        <>
          <Hint>{L("App::ConfirmScheduleHint")}</Hint>
          <Button type="button" variant="outline" size="sm" onClick={() => setConfirming(true)}>
            {L("App::ConfirmAction")}
          </Button>
        </>
      ) : null;
    }
    const act = ISSUE_ACTIONS[issue.kind];
    return (
      <Button
        type="button"
        variant="outline"
        size="sm"
        onClick={() =>
          openForm(
            act.kind === CORRECTION_KIND.ExcuseDay
              ? { kind: String(act.kind), excusedFlags: issue.flag }
              : act.kind === CORRECTION_KIND.AddPunch
                ? { kind: String(act.kind), punchSide: act.punchSide }
                : { kind: String(act.kind) },
          )
        }
      >
        {L(act.labelKey)}
      </Button>
    );
  };

  return (
    <Sheet open={props.open} onOpenChange={props.onOpenChange}>
      <SheetContent
        className="flex w-full flex-col gap-0 p-0 sm:max-w-2xl"
        // 默认会把焦点给第一个可聚焦元素；那是班次说明的问号时，抽屉一开就顶着一条悬停提示
        onOpenAutoFocus={(event) => {
          event.preventDefault();
          (event.currentTarget as HTMLElement).focus();
        }}
      >
        <SheetHeader className="gap-1 px-4 pt-4 pr-12 pb-3">
          <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-1">
            <SheetTitle className="text-[17px] leading-normal tabular-nums">
              <span className="sr-only">{L("App::DayDetails")} · </span>
              {date} {date ? L(WEEKDAY_KEYS[dayOfWeek(date)]) : ""}
            </SheetTitle>
            {props.employeeName || day.shiftName ? (
              <SheetDescription className="flex items-center gap-1.5">
                {[props.employeeName, day.shiftName].filter(Boolean).join(" · ")}
                <ShiftMatchHint day={day} />
              </SheetDescription>
            ) : null}
          </div>
          {isPresumedPresent(day.settlementMode) ? (
            <p className="text-sm text-muted-foreground">{L("App::DayPresumedPresent")}</p>
          ) : null}
          <ShiftMatchLine day={day} />
          <ClerkDayBanner day={day} />
          {day.hireDayExempt ? (
            <p className="text-sm text-muted-foreground">{L("App::DayHireDayExemptHint")}</p>
          ) : null}
          {day.leaveDayExempt ? (
            <p className="text-sm text-muted-foreground">{L("App::DayLeaveDayExemptHint")}</p>
          ) : null}
        </SheetHeader>

        <div className="flex flex-1 flex-col gap-3.5 overflow-y-auto px-4 pb-4">
          {/* 结论与动作在最上面：这天记了多少、哪里要处理、点哪个按钮，一眼看完再决定要不要往下翻证据 */}
          <DayVerdict
            day={day}
            showOvertime={props.showOvertime ?? false}
            issueAction={(issue) => (
              <>
                <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
                  {issueAction(issue)}
                </PermissionGuard>
                {issue.kind === "shiftMismatch" && props.scheduleAnomalies?.canSchedule ? (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => props.scheduleAnomalies?.reschedule([day])}
                  >
                    {L("App::ShiftMismatch:Reschedule")}
                  </Button>
                ) : null}
              </>
            )}
            scheduleRow={
              props.scheduleAnomalies && day.offSchedule ? (
                <OffScheduleVerdictRow day={day} actions={props.scheduleAnomalies} />
              ) : undefined
            }
            schedulePending={props.scheduleAnomalies !== undefined && day.offSchedule != null && day.offSchedule.review == null}
            footer={
              <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
                <div className="flex flex-wrap items-center gap-1.5">
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    aria-expanded={formOpen}
                    onClick={() => setFormOpen((current) => !current)}
                  >
                    {L("App::CorrectionNewEllipsis")}
                  </Button>
                  {props.scheduleAnomalies?.canSchedule ? (
                    <Button type="button" variant="ghost" size="sm" onClick={() => props.scheduleAnomalies?.editDay(day)}>
                      {L("App::DaySchedule:Action")}
                    </Button>
                  ) : null}
                  {confirmable && !shiftMismatch ? (
                    <span className="ml-auto flex items-center gap-1.5">
                      <Hint>{L("App::ConfirmDayHint")}</Hint>
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={() => setConfirming(true)}
                      >
                        {L("App::ConfirmAction")}
                      </Button>
                    </span>
                  ) : null}
                </div>
              </PermissionGuard>
            }
          />

          <WhyLine day={day} />

          {props.overtimeMachine}

          <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
            {formOpen ? (
            <form
              id={FORM_ID}
              ref={formRef}
              className="space-y-4 rounded-lg border border-border bg-card p-3"
              onSubmit={(event) => {
                event.preventDefault();
                void submit();
              }}
            >
              <div className="flex items-center justify-between">
                <SectionTitle>{L("App::CorrectionNew")}</SectionTitle>
                <Button type="button" variant="ghost" size="sm" onClick={() => setFormOpen(false)}>
                  {L("App::CorrectionShowLess")}
                </Button>
              </div>

              {errors.length > 0 ? <FormErrorSummary errors={errors} /> : null}

              <ToggleGroup
                type="single"
                variant="outline"
                value={values.kind}
                className="grid w-full grid-cols-4"
                onValueChange={(value) => {
                  if (value) patch({ kind: value });
                }}
              >
                {KIND_OPTIONS.map((kind) => (
                  <ToggleGroupItem key={kind} value={String(kind)} className="px-2">
                    {L(CORRECTION_KIND_KEYS[kind])}
                  </ToggleGroupItem>
                ))}
              </ToggleGroup>

              <p className="text-xs text-muted-foreground">
                {L(`App::CorrectionKindHint:${CORRECTION_KIND_NAMES[Number(values.kind)]}`)}
              </p>

              <KindField
                values={values}
                day={day}
                onChange={patch}
                durationPending={previewMutation.isPending}
                suggestedDays={preview?.suggestedDuration}
                totalMinutes={preview?.totalAppliedMinutes}
                leaveDateEntry={
                  props.suggestLeaveDate ? (
                    <PermissionGuard policy={AttendancePermissions.Employees.Terminate}>
                      <div className="space-y-2 rounded-lg border border-border bg-card p-3">
                        <p className="text-xs text-muted-foreground">
                          {L("App::CorrectionExcuseLeaveDateHint")}
                        </p>
                        <Button
                          type="button"
                          variant="outline"
                          size="sm"
                          onClick={() => setRegisteringLeaveDate(true)}
                        >
                          {L("App::RegisterLeaveDate")}
                        </Button>
                      </div>
                    </PermissionGuard>
                  ) : null
                }
              />

              {preview ? (
                <div className="space-y-2 rounded-lg border border-border bg-card p-3">
                  <SectionTitle>{L("App::CorrectionPreview")}</SectionTitle>
                  <PreviewTable preview={preview} />
                </div>
              ) : null}

              <div className="space-y-2">
                <Label htmlFor="correction-reason" className="flex items-center gap-1.5">
                  {L("App::CorrectionReason")}
                  <Hint>{L("App::CorrectionReasonHint")}</Hint>
                </Label>
                <Textarea
                  id="correction-reason"
                  value={values.reason}
                  maxLength={512}
                  placeholder={L("App::CorrectionReasonTooShort")}
                  onChange={(event) =>
                    setValues((current) => ({ ...current, reason: event.target.value }))
                  }
                />
              </div>

              <div className="space-y-2">
                <Label htmlFor="correction-attachments" className="flex items-center gap-1.5">
                  {L("App::CorrectionAttachments")}
                  <Hint>{L("App::CorrectionAttachmentHint")}</Hint>
                </Label>
                <input
                  id="correction-attachments"
                  type="file"
                  multiple
                  className="sr-only"
                  accept={CORRECTION_ATTACHMENT_ACCEPT}
                  onChange={(event) => {
                    setFiles([...(event.target.files ?? [])]);
                    setPreview(null);
                  }}
                />
                <div className="flex flex-wrap items-center gap-2">
                  {files.map((file) => (
                    <span
                      key={file.name}
                      className="flex items-center gap-1.5 rounded-md border border-border py-1 pr-1 pl-2 text-xs"
                    >
                      <Paperclip width={14} height={14} />
                      <span className="max-w-40 truncate">{file.name}</span>
                      <span className="text-muted-foreground tabular-nums">
                        {Math.max(1, Math.round(file.size / 1024))} KB
                      </span>
                      <Button
                        type="button"
                        variant="ghost"
                        size="icon"
                        className="size-5"
                        onClick={() => setFiles((current) => current.filter((f) => f !== file))}
                      >
                        <X width={14} height={14} />
                        <span className="sr-only">{L("Form:Cancel")}</span>
                      </Button>
                    </span>
                  ))}
                  {/* 原生 file 控件的文案是浏览器给的英文，中文界面里对不上，用按钮代劳 */}
                  <Button type="button" variant="outline" size="sm" asChild>
                    <label htmlFor="correction-attachments" className="cursor-pointer">
                      <Paperclip width={14} height={14} />
                      {L("App::CorrectionAttachmentAdd")}
                    </label>
                  </Button>
                </div>
              </div>
            </form>
            ) : null}
          </PermissionGuard>

          {/* 证据在动作之后：多数天看结论就够，要核实才往下翻 */}
          <DayEvidence day={day} showOvertime={props.showOvertime} hideResults />

          {confirming ? (
            <ConfirmDialog
              onOpenChange={setConfirming}
              employeeId={employeeId}
              employeeName={props.employeeName}
              periodCode={periodCode}
              dates={[date]}
            />
          ) : null}

          {/* 对话框自带 form，渲染在纠正表单之外：portal 出去的提交事件仍沿 React 树冒泡，
              套在里面会连带触发一次建纠正。整月零打卡时没有最后打卡日可播种，由 HR 自己选。 */}
          {registeringLeaveDate ? (
            <TerminateDialog
              open
              onOpenChange={setRegisteringLeaveDate}
              employeeId={employeeId}
              employeeName={props.employeeName}
              periodCode={periodCode}
              defaultLeaveDate=""
            />
          ) : null}
        </div>

        {/* 没在建纠正时不摆「确认纠正」：正常的天底下常驻一个主按钮，等于催人去改 */}
        {formOpen ? (
          <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
            <div className="flex items-center justify-end gap-2 border-t border-border px-4 py-3">
              <Button
                type="button"
                variant="outline"
                disabled={previewMutation.isPending || pending}
                onClick={() => void runPreview()}
              >
                {previewMutation.isPending ? (
                  <Loader2 width={14} height={14} className="animate-spin" />
                ) : null}
                {L("App::CorrectionPreview")}
              </Button>
              <Button type="submit" form={FORM_ID} disabled={pending}>
                {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
                {L("App::CorrectionConfirm")}
              </Button>
            </div>
          </PermissionGuard>
        ) : null}
      </SheetContent>
    </Sheet>
  );
}
