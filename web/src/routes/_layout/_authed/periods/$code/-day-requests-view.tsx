import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { TriangleAlert } from "lucide-react";
import { useMemo, useState } from "react";
import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementPeriodMakeupRequestDto as MakeupDto,
  JcStackAttendanceSettlementPeriodDayRequestDto as RequestDto,
} from "@/api/models";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  REQUEST_STATUS_APPROVED,
  REQUEST_STATUS_KEYS,
  REQUEST_STATUS_TONE,
} from "@/components/attendance/corrections";
import {
  type AdjustmentInput,
  adjustmentNote,
  requestKindLabel,
} from "@/components/attendance/request-adjustment";
import { formatRequestSpan } from "@/components/attendance/request-span";
import { useHoursFormat } from "@/components/attendance/time-format";
import { DataTable } from "@/components/data-table/data-table";
import { DataTableToolbar } from "@/components/data-table/data-table-toolbar";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { useDataTable } from "@/components/data-table/use-data-table";
import { useDataTableState } from "@/components/data-table/use-data-table-state";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { RowCountFooter } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";
import { DAY_PART_KEYS } from "@/routes/_layout/_authed/requests/-request-columns";
import { LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import { DAY_KIND } from "@/routes/_layout/_authed/schedules/-roster";

const ALL = "all";

/** 企微里还在审批中的单：通过并重新导入或同步前不参与核算。 */
export const REQUEST_STATUS_PENDING = 2;

/** 一个人本月还在审批中的假勤单张数，请假、外出、出差、补卡都算；驳回、撤销的不算——那些不会再变成计入。 */
export function pendingRequestCount(
  requests: { status?: number }[] | null | undefined,
  makeups: { status?: number }[] | null | undefined,
): number {
  return [...(requests ?? []), ...(makeups ?? [])].filter((item) => item.status === REQUEST_STATUS_PENDING).length;
}

const REQUEST_KIND_KEYS: Record<number, string> = {
  0: "App::RequestKind:Leave",
  1: "App::RequestKind:Outing",
  2: "App::RequestKind:BusinessTrip",
};

/** 同一张申请会挂在它覆盖的每一天上，按 Id 去重才是「这个月申请过几次」。 */
export function monthRequests(days: DayDto[]): RequestDto[] {
  const byId = new Map<string, RequestDto>();
  for (const day of days) {
    for (const request of day.requestDetails ?? []) {
      if (request.id && !byId.has(request.id)) byId.set(request.id, request);
    }
  }
  return [...byId.values()].sort((a, b) => (a.dateFrom ?? "").localeCompare(b.dateFrom ?? ""));
}

export interface PeriodShare {
  /** 与月报「请假天」同口径：每天按占当天的比例计，半天是 0.5。 */
  days: number;
  minutes: number;
  /** 这张单在本周期内、还没核算的天数；没核算就没有计入值，不能当成 0。 */
  uncalculatedDays: number;
  /** 这张单覆盖的班次与打卡不符待处理的天数：月报这些天整天不计，处理后才计入。 */
  pendingDays: number;
}

interface ShareDay {
  calculated?: boolean;
  kind?: number;
  issueFlags?: number;
  requestDetails?: { id?: string }[] | null;
  appliedRequests?: { requestId?: string; effectiveMinutes?: number; effectiveDays?: number }[] | null;
}

/** 与月报同一判定：已核算的工作日、生效值仍带班次与打卡不符。 */
function isShiftMismatchPending(day: ShareDay): boolean {
  return (
    !!day.calculated &&
    day.kind === DAY_KIND.ScheduledWorkday &&
    ((day.issueFlags ?? 0) & ISSUE_FLAG.ShiftMismatch) !== 0
  );
}

/** 核算每天存下了采用哪张单、计入多少，这张单在本周期的计入就是这些天的合计；
 *  同一天被两张单覆盖时按 requestId 拆开，不会重复。天数取后端给的未取整比例，对得上月报；
 *  班次与打卡不符待处理的天月报不计，这里也跳过，单列天数。 */
export function requestPeriodShare(days: ShareDay[], requestId: string): PeriodShare {
  let dayShare = 0;
  const share: PeriodShare = { days: 0, minutes: 0, uncalculatedDays: 0, pendingDays: 0 };
  for (const day of days) {
    const covered = (day.requestDetails ?? []).some((item) => item.id === requestId);
    if (!day.calculated && covered) {
      share.uncalculatedDays += 1;
    }
    if (isShiftMismatchPending(day)) {
      if (covered || (day.appliedRequests ?? []).some((item) => item.requestId === requestId)) {
        share.pendingDays += 1;
      }
      continue;
    }
    for (const item of day.appliedRequests ?? []) {
      if (item.requestId !== requestId) continue;
      dayShare += item.effectiveDays ?? 0;
      share.minutes += item.effectiveMinutes ?? 0;
    }
  }
  share.days = Math.round(dayShare * 100) / 100;
  return share;
}

export interface AdjustedDay {
  date?: string;
  rawMinutes?: number;
  effectiveMinutes?: number;
  adjustment: AdjustmentInput;
}

interface AdjustedDaySource {
  date?: string;
  appliedRequests?:
    | {
        requestId?: string;
        rawMinutes?: number;
        effectiveMinutes?: number;
        adjustment?: AdjustmentInput | null;
      }[]
    | null;
}

/** 这张单在哪几天被申请口径折算过；原因由后端的 `adjustment` 给，这里不推。 */
export function requestAdjustedDays(days: AdjustedDaySource[], requestId: string): AdjustedDay[] {
  const result: AdjustedDay[] = [];
  for (const day of days) {
    for (const item of day.appliedRequests ?? []) {
      if (item.requestId !== requestId || !item.adjustment) continue;
      result.push({
        date: day.date,
        rawMinutes: item.rawMinutes,
        effectiveMinutes: item.effectiveMinutes,
        adjustment: item.adjustment,
      });
    }
  }
  return result;
}

export function isCrossPeriod(
  request: { dateFrom?: string; dateTo?: string },
  period: { dateFrom?: string; dateTo?: string },
): boolean {
  if (!period.dateFrom || !period.dateTo) return false;
  return (
    (!!request.dateFrom && request.dateFrom.slice(0, 10) < period.dateFrom.slice(0, 10)) ||
    (!!request.dateTo && request.dateTo.slice(0, 10) > period.dateTo.slice(0, 10))
  );
}

interface RequestRow {
  request: RequestDto;
  /** 筛选用的类别：请假按假别，外出、出差、补卡各一类。 */
  category: string;
  /** 补卡单没有时段与计入值，单独带着原单，列上按补卡显示。 */
  makeup?: MakeupDto;
  /** 审批中、驳回、撤销的单核算不采用，没有计入值。 */
  share: PeriodShare | null;
  adjustedDays: AdjustedDay[];
  crossPeriod: boolean;
}

const MAKEUP_CATEGORY = "makeup";

/** 请假按假别分类，HR 筛「病假」「事假」比筛「请假」有用；外出、出差、补卡各成一类。 */
export function requestCategory(request: { kind?: number; leaveType?: number }): string {
  return request.kind === 0 && request.leaveType !== undefined ? `leave:${request.leaveType}` : `kind:${request.kind}`;
}

export function categoryLabel(category: string, L: Localize): string {
  if (category === MAKEUP_CATEGORY) return L("App::RequestKind:Makeup");
  const [type, value] = category.split(":");
  const key = (type === "leave" ? LEAVE_TYPE_KEYS : REQUEST_KIND_KEYS)[Number(value)];
  return key ? L(key) : value;
}

/** 补卡单借申请行的形状显示：日期就是补卡日期，「申报时长」一栏放补卡班次与补的时刻。 */
function makeupRow(makeup: MakeupDto): RequestRow {
  const time = makeup.punchTimeLocal?.slice(11, 16) ?? "";
  return {
    request: {
      id: makeup.id,
      status: makeup.status,
      dateFrom: makeup.date,
      dateTo: makeup.date,
      statedText: [makeup.slotText, time].filter(Boolean).join(" "),
      reason: makeup.reason,
      approvalComment: makeup.approvalComment,
      externalRecordId: makeup.externalRecordId,
      manual: makeup.manual,
      creatorName: makeup.creatorName,
      createdLocal: makeup.createdLocal,
    },
    category: MAKEUP_CATEGORY,
    makeup,
    share: null,
    adjustedDays: [],
    crossPeriod: false,
  };
}

/** `requests` 是后端给的整月全量（含没排班那几天的单）；没给时退回从逐日明细里拼，只看得到挂在有排班的天上的单。 */
function toRows(
  days: DayDto[],
  period: { dateFrom?: string; dateTo?: string } | undefined,
  requests: RequestDto[] | undefined,
  makeups: MakeupDto[],
): RequestRow[] {
  const rows: RequestRow[] = (requests ?? monthRequests(days)).map((request) => {
    const share =
      request.status === REQUEST_STATUS_APPROVED && request.id ? requestPeriodShare(days, request.id) : null;
    return {
      request,
      category: requestCategory(request),
      share,
      adjustedDays: request.id ? requestAdjustedDays(days, request.id) : [],
      crossPeriod: period ? isCrossPeriod(request, period) : false,
    };
  });
  rows.push(...makeups.map(makeupRow));
  return rows.sort((a, b) => (a.request.dateFrom ?? "").localeCompare(b.request.dateFrom ?? ""));
}

function KindCell(props: { row: RequestRow }) {
  const L = useLocalization();
  if (props.row.makeup) return <span>{L("App::RequestKind:Makeup")}</span>;
  return <EnumCell value={props.row.request.kind} keys={REQUEST_KIND_KEYS} />;
}

function EnumCell(props: { value: number | undefined; keys: Record<number, string> }) {
  const L = useLocalization();
  if (props.value === undefined) return <span className="text-muted-foreground">—</span>;
  const key = props.keys[props.value];
  return <span>{key ? L(key) : props.value}</span>;
}

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return null;
  return (
    <StatusBadge status={REQUEST_STATUS_TONE[props.status] ?? "neutral"}>
      {L(REQUEST_STATUS_KEYS[props.status])}
    </StatusBadge>
  );
}

/** 月报上多出来的假勤要能分清是企微来的还是系统里补的；补的写明谁、什么时候。 */
export function sourceText(
  request: { manual?: boolean; creatorName?: string | null; createdLocal?: string | null },
  L: Localize,
): { label: string; detail: string | null } {
  if (!request.manual) return { label: L("App::RequestSource:WeCom"), detail: null };
  const at = request.createdLocal
    ? L("App::RequestSourceAddedAt", `${request.createdLocal.slice(5, 10)} ${request.createdLocal.slice(11, 16)}`)
    : null;
  return {
    label: L("App::RequestSource:Manual"),
    detail: [request.creatorName, at].filter(Boolean).join(" · ") || null,
  };
}

function SourceCell(props: { row: RequestRow }) {
  const L = useLocalization();
  const { request } = props.row;
  const { label, detail } = sourceText(request, L);
  if (!request.manual) return <span className="text-muted-foreground">{label}</span>;
  return (
    <span className="inline-flex flex-col items-start gap-0.5 whitespace-nowrap">
      <StatusBadge status="info">{label}</StatusBadge>
      {detail ? <span className="text-xs text-muted-foreground">{detail}</span> : null}
    </span>
  );
}

function RequestSpanCell(props: { row: RequestRow }) {
  const L = useLocalization();
  const { request, crossPeriod } = props.row;
  return (
    <span className="whitespace-nowrap tabular-nums">
      {formatRequestSpan(request, (part) => (DAY_PART_KEYS[part] ? L(DAY_PART_KEYS[part]) : ""))}
      {crossPeriod ? <span className="ml-1.5 text-muted-foreground">{L("App::RequestCrossPeriod")}</span> : null}
    </span>
  );
}

/** 被折算的单在「计入本月」旁标出，悬停逐天说明系统按多少计、单据班内时长多少、为什么。 */
function AdjustmentMarker(props: { request: RequestDto; adjustedDays: AdjustedDay[] }) {
  const L = useLocalization();
  const { request, adjustedDays } = props;
  if (adjustedDays.length === 0) return null;
  const kindLabel = requestKindLabel(request.kind, request.leaveType, L);
  const notes = adjustedDays.map((day) => {
    const note = adjustmentNote(day.adjustment, day.rawMinutes, day.effectiveMinutes, kindLabel, L);
    return day.date ? `${day.date.slice(5, 7)}/${day.date.slice(8, 10)} ${note ?? ""}` : (note ?? "");
  });
  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <span
          tabIndex={0}
          role="img"
          aria-label={L("App::AdjustedMarker")}
          className="mr-1.5 inline-flex align-middle text-muted-foreground"
        >
          <TriangleAlert width={14} height={14} />
        </span>
      </TooltipTrigger>
      <TooltipContent className="max-w-96">
        <ul className="space-y-0.5">
          {notes.map((note) => (
            <li key={note}>{note}</li>
          ))}
        </ul>
      </TooltipContent>
    </Tooltip>
  );
}

function ShareCell(props: { row: RequestRow }) {
  const L = useLocalization();
  const formatDuration = useHoursFormat();
  const { share, adjustedDays, request } = props.row;
  if (!share) return <span className="text-muted-foreground">—</span>;
  const pendingNote =
    share.pendingDays > 0 ? (
      <span className="ml-1 text-xs text-muted-foreground">
        {L("App::RequestMonthSharePending", share.pendingDays)}
      </span>
    ) : null;
  if (share.days <= 0 && share.minutes <= 0) {
    if (share.uncalculatedDays > 0) {
      return (
        <span className="whitespace-nowrap text-muted-foreground">
          {L("App::RequestMonthShareNotCalculated")}
          {pendingNote}
        </span>
      );
    }
    return (
      <span className="whitespace-nowrap text-muted-foreground">
        —{pendingNote}
      </span>
    );
  }
  return (
    <span className="whitespace-nowrap tabular-nums">
      <AdjustmentMarker request={request} adjustedDays={adjustedDays} />
      {L("App::RequestMonthShareValue", share.days, formatDuration(share.minutes))}
      {share.uncalculatedDays > 0 ? (
        <span className="ml-1 text-xs text-muted-foreground">
          {L("App::RequestMonthSharePartial", share.uncalculatedDays)}
        </span>
      ) : null}
      {pendingNote}
    </span>
  );
}

const col = createAbpColumns<RequestRow>();

/** 本地数据、无服务端排序，全部列关掉排序，不给点了不动的箭头。 */
const columns: TableColumnDef<RequestRow>[] = [
  col.display({
    id: "dates",
    header: columnHeader("App::CorrectionDates"),
    cell: ({ row }) => <RequestSpanCell row={row.original} />,
  }),
  col.display({
    id: "kind",
    header: columnHeader("App::RequestKind"),
    cell: ({ row }) => <KindCell row={row.original} />,
  }),
  col.display({
    id: "leaveType",
    header: columnHeader("App::LeaveType"),
    cell: ({ row }) => <EnumCell value={row.original.request.leaveType} keys={LEAVE_TYPE_KEYS} />,
  }),
  col.display({
    id: "stated",
    header: columnHeader("App::RequestStatedDuration"),
    meta: { align: "right" },
    cell: ({ row }) => <span className="tabular-nums">{row.original.request.statedText ?? "—"}</span>,
  }),
  col.display({
    id: "share",
    header: columnHeader("App::RequestMonthShare"),
    meta: { align: "right" },
    cell: ({ row }) => <ShareCell row={row.original} />,
  }),
  col.display({
    id: "status",
    header: columnHeader("App::RequestStatus"),
    cell: ({ row }) => <StatusCell status={row.original.request.status} />,
  }),
  col.display({
    id: "source",
    header: columnHeader("App::RequestSource"),
    cell: ({ row }) => <SourceCell row={row.original} />,
  }),
  col.display({
    id: "comment",
    header: columnHeader("App::RequestApprovalComment"),
    // 驳回理由是复核时最要紧的一句，窄屏截断、靠 title 补全文
    cell: ({ row }) => (
      <span
        className="block max-w-80 truncate text-muted-foreground"
        title={row.original.request.approvalComment ?? undefined}
      >
        {row.original.request.approvalComment ?? "—"}
      </span>
    ),
  }),
];

/** 搜索覆盖表上的每一段文本：日期、申请类型、假别、申报时长、状态与审批意见。
 *  状态既能搜也能用下拉筛，两者互补——下拉是收敛到一类，搜索是一次性找到那张单。 */
function searchText(row: RequestRow, L: Localize): string {
  const { request } = row;
  const kindKey = row.makeup ? "App::RequestKind:Makeup" : request.kind === undefined ? "" : REQUEST_KIND_KEYS[request.kind];
  const leaveKey = request.leaveType === undefined ? "" : LEAVE_TYPE_KEYS[request.leaveType];
  const statusKey = request.status === undefined ? "" : REQUEST_STATUS_KEYS[request.status];
  return [
    request.dateFrom ?? "",
    request.dateTo ?? "",
    kindKey ? L(kindKey) : "",
    leaveKey ? L(leaveKey) : "",
    request.statedText ?? "",
    statusKey ? L(statusKey) : "",
    request.approvalComment ?? "",
  ]
    .join(" ")
    .toLowerCase();
}

/**
 * 本月申请单独成一个视图：它是复核的上下文而不是主角，常驻在日历上方时
 * 十几条假单会把日历挤下屏幕；要看的时候切过来，一张表看全。
 */
export function DayRequestsView(props: {
  days: DayDto[];
  period?: { dateFrom?: string; dateTo?: string };
  requests?: RequestDto[];
  makeups?: MakeupDto[];
  /** 进来时先按这个状态筛，从「待审核假勤」卡片点过来用；之后仍可改回全部。 */
  initialStatus?: number;
}) {
  const L = useLocalization();
  // Radix 的 Select 不接受空字符串作为选项值，用一个哨兵值代表「全部」
  const [status, setStatus] = useState(props.initialStatus === undefined ? ALL : String(props.initialStatus));
  const [category, setCategory] = useState(ALL);
  const state = useDataTableState();
  const { filter } = state.params;
  const { dateFrom, dateTo } = props.period ?? {};
  const all = useMemo(
    () => toRows(props.days, { dateFrom, dateTo }, props.requests, props.makeups ?? []),
    [props.days, dateFrom, dateTo, props.requests, props.makeups],
  );
  const rows = useMemo(() => {
    const term = filter.trim().toLowerCase();
    return all.filter(
      (item) =>
        (status === ALL || String(item.request.status) === status) &&
        (category === ALL || item.category === category) &&
        (!term || searchText(item, L).includes(term)),
    );
  }, [all, status, category, filter, L]);
  const statuses = useMemo(
    () => [...new Set(all.map((item) => item.request.status).filter((value) => value !== undefined))],
    [all],
  );
  const categories = useMemo(() => [...new Set(all.map((item) => item.category))], [all]);
  const table = useDataTable({ columns, data: rows, state });

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap gap-2">
        {categories.length > 1 ? (
          <Select value={category} onValueChange={setCategory}>
            <SelectTrigger className="w-44" size="sm" aria-label={L("App::RequestCategory")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL}>{L("App::RequestCategoryAll")}</SelectItem>
              {categories.map((value) => (
                <SelectItem key={value} value={value}>
                  {categoryLabel(value, L)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        ) : null}
        {statuses.length > 1 ? (
          <Select value={status} onValueChange={setStatus}>
            <SelectTrigger className="w-44" size="sm" aria-label={L("App::RequestStatus")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL}>{L("App::All")}</SelectItem>
              {statuses.map((value) => (
                <SelectItem key={value} value={String(value)}>
                  {L(REQUEST_STATUS_KEYS[value as number])}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        ) : null}
      </div>

      <DataTable
        table={table}
        // 搜不到不等于这个月没申请过，两种空态不能共用一句话
        empty={filter ? L("Table:Empty") : L("App::CorrectionNoRequests")}
        footer={() => <RowCountFooter count={rows.length} />}
      >
        <DataTableToolbar table={table} searchPlaceholder={L("App::DayRequestSearchHint")} />
      </DataTable>
    </div>
  );
}
