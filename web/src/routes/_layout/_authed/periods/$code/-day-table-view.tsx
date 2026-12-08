import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import type { SortingState } from "@tanstack/react-table";
import { useMemo } from "react";
import type {
  JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as MachineDayDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  CORRECTED_METRICS,
  dayReviewState,
  rawIfDiffers,
} from "@/components/attendance/corrections";
import { dayOfWeek } from "@/components/attendance/time";
import { useDurationFormat } from "@/components/attendance/time-format";
import { DataTable } from "@/components/data-table/data-table";
import { workFigureState } from "@/routes/_layout/_authed/periods/$code/-day-verdict";
import { ISSUE_KEYS, issueTone } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { dayFigureMetrics } from "@/routes/_layout/_authed/periods/$code/-overtime";
import { DataTableColumnsMenu } from "@/components/data-table/data-table-columns-menu";
import { DataTableToolbar } from "@/components/data-table/data-table-toolbar";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { useDataTable } from "@/components/data-table/use-data-table";
import { useDataTableState } from "@/components/data-table/use-data-table-state";
import { Button } from "@/components/ui/button";
import { DAY_KIND_KEYS, issueFlagKeys } from "@/routes/_layout/_authed/periods/-employee-days";
import {
  CalculatedCell,
  GroupsCell,
  HoursCell,
  NotesCell,
  RowCountFooter,
  SegmentLine,
  WEEKDAY_KEYS,
} from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { compareDayGroups } from "@/routes/_layout/_authed/periods/$code/-group-comparison";

/** 被纠正改过的指标：生效值照常，原算值划线跟在后面。没改过的天只显示一个数。 */
const WORK_MINUTES_KEY = "App::DayWorkMinutes";

function CorrectedMinutesCell(props: {
  day: DayDto;
  metric: (typeof CORRECTED_METRICS)[number];
}) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  // 缺卡日后端没算出工时才写「缺卡未计」；算出来了（多段班首末卡都在、组里设了照算）就照常显示，与日历格、当日详情同一口径
  if (props.metric.key === WORK_MINUTES_KEY && workFigureState(props.day) === "unknown") {
    return <span className="text-muted-foreground">{L("App::DayWorkUnknownOnMissingPunch")}</span>;
  }
  const effective = props.metric.effective(props.day);
  const raw = rawIfDiffers(effective, props.metric.raw(props.day));
  return (
    <>
      {formatDuration(effective)}
      {raw === null ? null : (
        <span className="ml-2 text-muted-foreground line-through">{formatDuration(raw)}</span>
      )}
    </>
  );
}

function DateCell(props: { date: string }) {
  const L = useLocalization();
  return (
    <span className="whitespace-nowrap tabular-nums">
      {props.date}
      {props.date ? (
        <span className="ml-2 text-muted-foreground">{L(WEEKDAY_KEYS[dayOfWeek(props.date)])}</span>
      ) : null}
    </span>
  );
}

function KindCell(props: { kind: number | undefined }) {
  const L = useLocalization();
  const key = DAY_KIND_KEYS[props.kind ?? 0];
  return <span className="whitespace-nowrap">{key ? L(key) : props.kind}</span>;
}

function IssuesCell(props: { day: DayDto }) {
  const L = useLocalization();
  const reviewState = dayReviewState(props.day);
  return (
    <div className="flex flex-wrap gap-1">
      {issueFlagKeys(props.day.issueFlags).map((key) => (
        <StatusBadge key={key} status="warning">
          {L(key)}
        </StatusBadge>
      ))}
      {reviewState === "corrected" ? (
        <StatusBadge status="success">{L("App::DayCorrected")}</StatusBadge>
      ) : null}
      {reviewState === "confirmed" ? (
        <StatusBadge status="info">{L("App::DayConfirmed")}</StatusBadge>
      ) : null}
      {props.day.hireDayExempt ? (
        <StatusBadge status="info">{L("App::DayHireDayExempt")}</StatusBadge>
      ) : null}
      {props.day.leaveDayExempt ? (
        <StatusBadge status="info">{L("App::DayLeaveDayExempt")}</StatusBadge>
      ) : null}
    </div>
  );
}

function LinksCell(props: { day: DayDto; employeeId: string }) {
  const L = useLocalization();
  const date = props.day.date ?? "";
  // 深链带的是同一天的起止，落到打卡/申请页就是这个人这一天的原始记录
  const dayRange = { EmployeeId: props.employeeId, From: date, To: date };
  return (
    <>
      <Link to="/punches" search={dayRange} className="text-sm underline-offset-4 hover:underline">
        {L("App::DayPunchesLink")}
      </Link>
      <Link
        to="/requests"
        search={dayRange}
        className="ml-3 text-sm underline-offset-4 hover:underline"
      >
        {L("App::DayRequestsLink")}
      </Link>
    </>
  );
}

function ReviewCell(props: { day: DayDto; onReview: (day: DayDto) => void }) {
  const L = useLocalization();
  return (
    <Button type="button" variant="outline" size="sm" onClick={() => props.onReview(props.day)}>
      {L("App::DayDetails")}
    </Button>
  );
}

/** 加班打卡精确到分；没算出来的天写原因。 */
function MachineCell(props: { machine: MachineDayDto | undefined; duration: "thresholdMinutes" | "minutes" }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const issue = props.machine?.issue ?? 0;
  const issueKey = ISSUE_KEYS[issue];
  // 两列并排，原因只写在后一列
  if (issueKey) {
    return props.duration === "minutes" ? <StatusBadge status={issueTone(issue)}>{L(issueKey)}</StatusBadge> : null;
  }
  return <>{formatDuration(props.machine?.[props.duration])}</>;
}

const col = createAbpColumns<DayDto>();

const metricColumn = (metric: (typeof CORRECTED_METRICS)[number]): TableColumnDef<DayDto> =>
  col.display({
    id: metric.key,
    header: columnHeader(metric.key),
    meta: { align: "right", className: "whitespace-nowrap" },
    cell: ({ row }) => <CorrectedMinutesCell day={row.original} metric={metric} />,
  });

const hoursColumn = (
  id: string,
  label: string,
  pick: (day: DayDto) => number | null | undefined,
): TableColumnDef<DayDto> =>
  col.display({
    id,
    header: columnHeader(label),
    meta: { align: "right" },
    cell: ({ row }) => <HoursCell minutes={pick(row.original)} />,
  });

const metric = (key: string) => dayFigureMetrics(true).find((item) => item.key === key)!;

/** 只有日期与异常两列可排序：日期是 HR 唯一会倒着看的序，异常按条数聚到一起才好逐条复核；
 *  其余列排了对复核没帮助，给一个点了也不动的箭头只会添堵。
 *  这两列得带 accessor（`accessorKey` 或 `accessorFn`），v9 的 `getCanSort` 认这个，
 *  display 列永远不可排；真正的比较在 `sortDays` 里做，因为 `useDataTable` 走 manualSorting。 */
const BASE_COLUMNS: TableColumnDef<DayDto>[] = [
  col.text("date", "App::DayDate", {
    cell: ({ row }) => <DateCell date={row.original.date ?? ""} />,
  }),
  col.display({
    id: "kind",
    header: columnHeader("App::DayKind"),
    cell: ({ row }) => <KindCell kind={row.original.kind} />,
  }),
  col.display({
    id: "shift",
    header: columnHeader("App::DayShift"),
    meta: { className: "whitespace-nowrap" },
    cell: ({ row }) => row.original.shiftName || "—",
  }),
  col.display({
    id: "groups",
    header: columnHeader("App::DayGroupsColumn"),
    cell: ({ row }) => <GroupsCell day={row.original} />,
  }),
  col.display({
    id: "calculated",
    header: columnHeader("App::DayCalculated"),
    cell: ({ row }) => <CalculatedCell day={row.original} />,
  }),
  col.display({
    id: "segments",
    header: columnHeader("App::DaySegments"),
    cell: ({ row }) =>
      row.original.segments?.length ? (
        row.original.segments.map((segment) => (
          <SegmentLine key={segment.index} segment={segment} />
        ))
      ) : (
        <span className="text-muted-foreground">—</span>
      ),
  }),
  metricColumn(metric("App::DayWorkMinutes")),
  metricColumn(metric("App::DayLateMinutes")),
  metricColumn(metric("App::DayEarlyLeaveMinutes")),
  metricColumn(metric("App::DayAbsentMinutes")),
  metricColumn(metric("App::DayOvertimeMinutes")),
  hoursColumn("leave", "App::DayLeaveMinutes", (day) => day.leaveMinutes),
  hoursColumn("outing", "App::DayOutingMinutes", (day) => day.outingMinutes),
  hoursColumn("businessTrip", "App::DayBusinessTripMinutes", (day) => day.businessTripMinutes),
  {
    id: "issues",
    accessorFn: (day) => issueFlagKeys(day.issueFlags).length,
    header: columnHeader("App::DayIssues"),
    cell: ({ row }) => <IssuesCell day={row.original} />,
  },
  col.display({
    id: "notes",
    header: columnHeader("App::DayNotes"),
    cell: ({ row }) => <NotesCell day={row.original} />,
  }),
];

const DAY_SORTERS: Record<string, (a: DayDto, b: DayDto) => number> = {
  date: (a, b) => (a.date ?? "").localeCompare(b.date ?? ""),
  issues: (a, b) => issueFlagKeys(a.issueFlags).length - issueFlagKeys(b.issueFlags).length,
};

function sortDays(days: DayDto[], sorting: SortingState): DayDto[] {
  const [sort] = sorting;
  const compare = sort ? DAY_SORTERS[sort.id] : undefined;
  if (!compare || !sort) return days;
  // 不用 sort 后再 reverse：reverse 连相等元素的先后也颠倒，同名次的天两个方向下顺序会不一致
  return [...days].sort((a, b) => (sort.desc ? -compare(a, b) : compare(a, b)));
}

/** 搜的是 HR 在这张表上认得出的文本：日期、星期、日类型、班次、异常标志与备注。
 *  分钟数刻意不进——数字子串误命中太多（搜 "9" 命中 "90"），要按数值找该用排序。 */
function searchText(day: DayDto, L: Localize): string {
  const kindKey = DAY_KIND_KEYS[day.kind ?? 0];
  const groups = compareDayGroups(day);
  return [
    day.date ?? "",
    day.date ? L(WEEKDAY_KEYS[dayOfWeek(day.date)]) : "",
    kindKey ? L(kindKey) : "",
    day.shiftName ?? "",
    groups.wecom?.name ?? "",
    groups.roster && "name" in groups.roster ? groups.roster.name : "",
    groups.assigned?.name ?? "",
    ...issueFlagKeys(day.issueFlags).map((key) => L(key)),
    ...(day.hireDayExempt ? [L("App::DayHireDayExempt")] : []),
    ...(day.leaveDayExempt ? [L("App::DayLeaveDayExempt")] : []),
    ...(day.warnings ?? []).map((code) => {
      const key = `App::CalcWarning:${code}`;
      const text = L(key);
      return text === key ? code : text;
    }),
    ...(day.requests ?? []),
  ]
    .join(" ")
    .toLowerCase();
}

export function DayTableView(props: {
  days: DayDto[];
  employeeId: string;
  /** 引用必须稳定：它进 `columns` 的 memo 依赖，每渲染换新引用会让整张表的列模型重建。 */
  onReview: (day: DayDto) => void;
  /** 这个人这个月要不要摆出「加班」列，口径见 `periodShowsOvertime`。 */
  showOvertime: boolean;
  /** 按日期索引的加班打卡，引用要稳定；不传就没有「加班打卡」列。 */
  machineDays?: ReadonlyMap<string, MachineDayDto>;
}) {
  const L = useLocalization();
  const { days, employeeId, onReview, showOvertime, machineDays } = props;
  // 一个月的日行都在手上，过滤与排序都在客户端做；useDataTable 只给状态，过滤要自己接
  const state = useDataTableState();
  const { filter } = state.params;
  const { sorting } = state;

  const rows = useMemo(() => {
    const term = filter.trim().toLowerCase();
    const matched = term ? days.filter((day) => searchText(day, L).includes(term)) : days;
    return sortDays(matched, sorting);
  }, [days, filter, sorting, L]);

  /* 「核算状态」列按需出现。整月算完时它每行都是「已核算」，白占 82px 排在第四位；而有任何一天
     没算时，它显示的是「为什么还没算」——那正是这一页要看的东西，所以不能一删了之。
     取成布尔值再进下面的 memo 依赖：`days` 每渲染可能换引用，布尔值不会，列模型才不会反复重建。 */
  const allCalculated = useMemo(
    () => days.length > 0 && days.every((day) => day.calculated),
    [days],
  );

  const columns = useMemo<TableColumnDef<DayDto>[]>(
    () => [
      ...BASE_COLUMNS.filter(
        (column) =>
          !(allCalculated && column.id === "calculated") &&
          !(!showOvertime && column.id === "App::DayOvertimeMinutes"),
      ).flatMap((column) =>
        // 紧跟在月报加班之后、请假之前
        machineDays && column.id === "leave"
          ? [
              col.display({
                id: "overtimeMachineValid1",
                header: columnHeader("App::OvertimeMachine:TitleValid1"),
                meta: { align: "right", className: "whitespace-nowrap" },
                cell: ({ row }) => <MachineCell machine={machineDays.get(row.original.date ?? "")} duration="thresholdMinutes" />,
              }),
              col.display({
                id: "overtimeMachineValid2",
                header: columnHeader("App::OvertimeMachine:TitleValid2"),
                meta: { align: "right", className: "whitespace-nowrap" },
                cell: ({ row }) => <MachineCell machine={machineDays.get(row.original.date ?? "")} duration="minutes" />,
              }),
              column,
            ]
          : [column],
      ),
      col.display({
        id: "links",
        header: columnHeader("App::DayLinks"),
        meta: { className: "whitespace-nowrap" },
        cell: ({ row }) => <LinksCell day={row.original} employeeId={employeeId} />,
      }),
      col.display({
        id: "review",
        header: columnHeader("App::DayDetails"),
        meta: { className: "whitespace-nowrap" },
        cell: ({ row }) => <ReviewCell day={row.original} onReview={onReview} />,
      }),
    ],
    [employeeId, onReview, allCalculated, showOvertime, machineDays],
  );

  const table = useDataTable({ columns, data: rows, state });

  return (
    <DataTable
      table={table}
      // 搜不到东西时说「这个周期没有排班日」是假话，那是搜索的锅不是周期的锅
      empty={filter ? L("Table:Empty") : L("App::DaysEmpty")}
      footer={() => <RowCountFooter count={rows.length} />}
    >
      <DataTableToolbar table={table} searchPlaceholder={L("App::DaySearchHint")}>
        <DataTableColumnsMenu table={table} />
      </DataTableToolbar>
    </DataTable>
  );
}
