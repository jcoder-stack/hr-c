import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useState } from "react";
import type {
  JcStackAttendanceRequestBusinessTripRequestDto,
  JcStackAttendanceRequestLeaveRequestDto,
  JcStackAttendanceRequestMakeupRequestDto,
  JcStackAttendanceRequestOutingRequestDto,
} from "@/api/models";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { Sheet, SheetContent, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { type Status, StatusBadge } from "@/components/abp/table/status-badge";
import { EmployeeCell } from "@/components/attendance/entity-cells";
import { formatRequestSpan } from "@/components/attendance/request-span";
import { Instant, useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant, toDateInput } from "@/components/attendance/time";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";

/** 后端枚举取值，enum 列预设按值查表渲染，不在这里凭记忆编号——照 src/api/models/ 的实际成员抄。 */
export const IMPORTED_REQUEST_STATUS_KEYS: Record<number, string> = {
  0: "App::ImportedRequestStatus:Approved",
  1: "App::ImportedRequestStatus:Revoked",
  2: "App::ImportedRequestStatus:Pending",
  3: "App::ImportedRequestStatus:Rejected",
};

/** 只有已通过的单子参与核算，其余三种是上下文，不给成功色。 */
const IMPORTED_REQUEST_STATUS_TONE: Record<number, Status> = {
  0: "success",
  1: "neutral",
  2: "warning",
  3: "error",
};

export const REQUEST_GRANULARITY_KEYS: Record<number, string> = {
  0: "App::RequestGranularity:Hourly",
  1: "App::RequestGranularity:HalfDay",
};

/** 半天粒度专用，Hourly 粒度的请假没有半天概念。 */
const REQUEST_GRANULARITY_HALF_DAY = 1;

export const DAY_PART_KEYS: Record<number, string> = {
  0: "App::DayPart:Morning",
  1: "App::DayPart:Afternoon",
};

export const DURATION_UNIT_KEYS: Record<number, string> = {
  0: "App::DurationUnit:Hours",
  1: "App::DurationUnit:Days",
};

function RequestStatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  // 缺失状态不该兜成 0（已通过）——那是枚举里最「正常」的取值，会把「数据缺失」误读成「合规」。
  if (props.status === undefined) return null;
  const key = IMPORTED_REQUEST_STATUS_KEYS[props.status];
  return (
    <StatusBadge status={IMPORTED_REQUEST_STATUS_TONE[props.status] ?? "neutral"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

/** 请假的起止：按小时的带真实时间点，与外出同一种写法；只显示日期时 1 小时的假看不出几点。半天的见 HalfDayPeriod。 */
export function formatLeavePeriod(
  input: {
    dateFrom?: string;
    dateTo?: string;
    startUtc?: string | null;
    endUtc?: string | null;
  },
  timeZone: string,
): string {
  if (input.startUtc && input.endUtc) return formatOutingPeriod(input.startUtc, input.endUtc, timeZone);
  return `${toDateInput(input.dateFrom) || "—"} ~ ${toDateInput(input.dateTo) || "—"}`;
}

/** 半天粒度的起止：换算到班次上的时刻，上下午作提示；列表跨年，带年份。 */
function HalfDayPeriod(props: {
  record: {
    dateFrom?: string;
    dateTo?: string;
    startPart?: number | null;
    endPart?: number | null;
    resolvedStartLocal?: string | null;
    resolvedEndLocal?: string | null;
  };
}) {
  const L = useLocalization();
  const { record } = props;
  return (
    <span className="tabular-nums">
      {formatRequestSpan(
        {
          ...record,
          granularity: REQUEST_GRANULARITY_HALF_DAY,
          // 缺失半天不该兜成 0（上午）——半天粒度下这是真实数据，兜错值会显示一个没发生过的半天。
          startPart: record.startPart ?? undefined,
          endPart: record.endPart ?? undefined,
        },
        (part) => (DAY_PART_KEYS[part] ? L(DAY_PART_KEYS[part]) : ""),
        { withYear: true },
      )}
    </span>
  );
}

function LeavePeriodCell(props: { record: JcStackAttendanceRequestLeaveRequestDto }) {
  const timeZone = useTenantTimeZone();
  const { record } = props;
  if (record.granularity === REQUEST_GRANULARITY_HALF_DAY) return <HalfDayPeriod record={record} />;
  return <span className="tabular-nums">{formatLeavePeriod(record, timeZone)}</span>;
}

/** 出差固定按半天定位起止（无小时粒度）。 */
function TripPeriodCell(props: { record: JcStackAttendanceRequestBusinessTripRequestDto }) {
  return <HalfDayPeriod record={props.record} />;
}

/** 外出的起止带时刻：startUtc/endUtc 是真实时间点，按租户时区展示，不是纯日历日。 */
export function formatOutingPeriod(startUtc: string | undefined, endUtc: string | undefined, timeZone: string): string {
  return `${formatInstant(startUtc, timeZone) || "—"} ~ ${formatInstant(endUtc, timeZone) || "—"}`;
}

function OutingPeriodCell(props: { record: JcStackAttendanceRequestOutingRequestDto }) {
  const timeZone = useTenantTimeZone();
  return (
    <span className="tabular-nums">
      {formatOutingPeriod(props.record.startUtc, props.record.endUtc, timeZone)}
    </span>
  );
}

/** 申报时长：数值靠右对齐用 tabular-nums，整数不补零，小数统一两位。 */
export function formatStatedDuration(duration: number | undefined, unitLabel: string): string {
  if (duration === undefined || Number.isNaN(duration)) return "";
  const text = Number.isInteger(duration) ? String(duration) : duration.toFixed(2);
  return unitLabel ? `${text} ${unitLabel}` : text;
}

function StatedDurationCell(props: { duration: number | undefined; unit: number | undefined }) {
  const L = useLocalization();
  // 缺失单位不该兜成 0（小时）——那会把「不知道单位」显示成一个确定但可能错误的单位。
  const unitKey = props.unit === undefined ? undefined : DURATION_UNIT_KEYS[props.unit];
  return <>{formatStatedDuration(props.duration, unitKey ? L(unitKey) : "")}</>;
}

/**
 * 事由绝大多数只有几个字，极少数是整封申请书（实测最长 260 字，还带换行）。
 * 那几条会把行高撑成一屏，毁掉所有人的阅读，所以压成一行、溢出省略。
 * 单靠 `truncate` 不够：换行不是溢出，会照样把单元格顶高。
 *
 * 全文点开看，不放 `title`：原生提示在触屏上根本够不着，长文本还会被系统自己截断，
 * 等于把「还有更多」这件事藏了起来。抽屉挂在单元格上而不是页面上——列定义是模块级常量，
 * 从那里够不到页面状态，而每个单元格只需要开自己这一条。
 */
function ReasonCell(props: { reason: string | null | undefined; title?: string }) {
  const L = useLocalization();
  const [open, setOpen] = useState(false);
  const full = props.reason?.trim();
  const oneLine = full?.replace(/\s+/g, " ");
  if (!oneLine || !full) return <span className="text-muted-foreground">—</span>;
  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        className="block max-w-80 cursor-pointer truncate text-left underline-offset-4 hover:underline"
      >
        {oneLine}
      </button>
      <Sheet open={open} onOpenChange={setOpen}>
        <SheetContent className="w-full sm:max-w-lg">
          <SheetHeader>
            <SheetTitle>{L(props.title ?? "App::RequestReasonFull")}</SheetTitle>
          </SheetHeader>
          <div className="overflow-y-auto px-4 pb-4">
            <p className="text-sm whitespace-pre-wrap">{full}</p>
          </div>
        </SheetContent>
      </Sheet>
    </>
  );
}

interface SourcedRecord {
  correctionId?: string | null;
  creatorName?: string | null;
  creationTime?: string;
}

function SourceCell(props: { record: SourcedRecord }) {
  const L = useLocalization();
  const { record } = props;
  if (!record.correctionId) return <span className="text-muted-foreground">{L("App::RequestSource:WeCom")}</span>;
  return (
    <span className="inline-flex flex-col items-start gap-0.5 whitespace-nowrap">
      <StatusBadge status="info">{L("App::RequestSource:Manual")}</StatusBadge>
      <span className="text-xs text-muted-foreground">
        {record.creatorName ? `${record.creatorName} · ` : ""}
        <Instant value={record.creationTime} />
      </span>
    </span>
  );
}

/** 来源列：HR 在系统里补的单要能和企微来的分开，并写明谁、什么时候补的。四张表共用。 */
function sourceColumn<TRecord extends SourcedRecord>(col: ReturnType<typeof createAbpColumns<TRecord>>) {
  return col.display({
    id: "source",
    header: columnHeader("App::RequestSource"),
    cell: ({ row }) => <SourceCell record={row.original} />,
    enableSorting: false,
  });
}

/** 事由列：请假与补卡共用，两张表的数据形态一样。 */
function reasonColumn<TRecord extends { reason?: string | null }>(
  col: ReturnType<typeof createAbpColumns<TRecord>>,
) {
  return col.display({
    id: "reason",
    header: columnHeader("App::RequestReason"),
    cell: ({ row }) => <ReasonCell reason={row.original.reason} />,
  });
}

/** 审批意见列：企微「审批流程」原文，驳回的单靠它说明理由；和事由一样可能是长文，同一种截断与抽屉。 */
export function approvalCommentColumn<TRecord extends { approvalComment?: string | null }>(
  col: ReturnType<typeof createAbpColumns<TRecord>>,
) {
  return col.display({
    id: "approvalComment",
    header: columnHeader("App::RequestApprovalComment"),
    cell: ({ row }) => (
      <ReasonCell reason={row.original.approvalComment} title="App::RequestApprovalComment" />
    ),
  });
}

const leaveCol = createAbpColumns<JcStackAttendanceRequestLeaveRequestDto>();
export const leaveColumns = [
  leaveCol.display({
    id: "employeeId",
    header: columnHeader("App::AssignmentEmployee"),
    cell: ({ row }) => <EmployeeCell name={row.original.employeeName} id={row.original.employeeId} />,
  }),
  leaveCol.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  leaveCol.enum("leaveType", "App::LeaveType", { map: LEAVE_TYPE_KEYS, enableSorting: false }),
  leaveCol.enum("granularity", "App::RequestGranularity", {
    map: REQUEST_GRANULARITY_KEYS,
    enableSorting: false,
  }),
  leaveCol.display({
    id: "period",
    header: columnHeader("App::RequestPeriod"),
    cell: ({ row }) => <LeavePeriodCell record={row.original} />,
    enableSorting: false,
  }),
  leaveCol.display({
    id: "stated",
    header: columnHeader("App::RequestStated"),
    meta: { align: "right" },
    cell: ({ row }) => (
      <StatedDurationCell duration={row.original.statedDuration} unit={row.original.statedUnit} />
    ),
    enableSorting: false,
  }),
  leaveCol.display({
    id: "status",
    header: columnHeader("App::RequestStatus"),
    cell: ({ row }) => <RequestStatusCell status={row.original.status} />,
    enableSorting: false,
  }),
  sourceColumn(leaveCol),
  reasonColumn(leaveCol),
];

const outingCol = createAbpColumns<JcStackAttendanceRequestOutingRequestDto>();
export const outingColumns = [
  outingCol.display({
    id: "employeeId",
    header: columnHeader("App::AssignmentEmployee"),
    cell: ({ row }) => <EmployeeCell name={row.original.employeeName} id={row.original.employeeId} />,
  }),
  outingCol.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  outingCol.display({
    id: "period",
    header: columnHeader("App::RequestPeriod"),
    cell: ({ row }) => <OutingPeriodCell record={row.original} />,
    enableSorting: false,
  }),
  outingCol.text("location", "App::RequestLocation", { enableSorting: false }),
  outingCol.display({
    id: "stated",
    header: columnHeader("App::RequestStated"),
    meta: { align: "right" },
    cell: ({ row }) => (
      <StatedDurationCell duration={row.original.statedDuration} unit={row.original.statedUnit} />
    ),
    enableSorting: false,
  }),
  outingCol.display({
    id: "status",
    header: columnHeader("App::RequestStatus"),
    cell: ({ row }) => <RequestStatusCell status={row.original.status} />,
    enableSorting: false,
  }),
  sourceColumn(outingCol),
];

const tripCol = createAbpColumns<JcStackAttendanceRequestBusinessTripRequestDto>();
export const businessTripColumns = [
  tripCol.display({
    id: "employeeId",
    header: columnHeader("App::AssignmentEmployee"),
    cell: ({ row }) => <EmployeeCell name={row.original.employeeName} id={row.original.employeeId} />,
  }),
  tripCol.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  tripCol.display({
    id: "period",
    header: columnHeader("App::RequestPeriod"),
    cell: ({ row }) => <TripPeriodCell record={row.original} />,
    enableSorting: false,
  }),
  tripCol.text("destination", "App::RequestDestination", { enableSorting: false }),
  tripCol.display({
    id: "stated",
    header: columnHeader("App::RequestStated"),
    meta: { align: "right" },
    cell: ({ row }) => (
      <StatedDurationCell duration={row.original.statedDuration} unit={row.original.statedUnit} />
    ),
    enableSorting: false,
  }),
  tripCol.display({
    id: "status",
    header: columnHeader("App::RequestStatus"),
    cell: ({ row }) => <RequestStatusCell status={row.original.status} />,
    enableSorting: false,
  }),
  sourceColumn(tripCol),
];

const makeupCol = createAbpColumns<JcStackAttendanceRequestMakeupRequestDto>();
export const makeupColumns = [
  makeupCol.display({
    id: "employeeId",
    header: columnHeader("App::AssignmentEmployee"),
    cell: ({ row }) => <EmployeeCell name={row.original.employeeName} id={row.original.employeeId} />,
  }),
  makeupCol.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  makeupCol.date("date", "App::RequestMakeupDate", { enableSorting: false }),
  makeupCol.text("slotText", "App::RequestMakeupSlot", { enableSorting: false }),
  makeupCol.display({
    id: "punchTimeUtc",
    header: columnHeader("App::PunchTime"),
    cell: ({ row }) => <Instant value={row.original.punchTimeUtc} />,
  }),
  makeupCol.display({
    id: "submittedAtUtc",
    header: columnHeader("App::RequestSubmittedAt"),
    cell: ({ row }) => <Instant value={row.original.submittedAtUtc} />,
  }),
  makeupCol.display({
    id: "status",
    header: columnHeader("App::RequestStatus"),
    cell: ({ row }) => <RequestStatusCell status={row.original.status} />,
    enableSorting: false,
  }),
  sourceColumn(makeupCol),
  reasonColumn(makeupCol),
];
