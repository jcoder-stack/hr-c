import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ChevronRight, Download } from "lucide-react";
import { type ReactNode, useMemo } from "react";
import {
  getGetApiAttendanceIssuesByEmployeeQueryKey,
  useGetApiAttendanceIssuesByEmployee,
} from "@/api/endpoints/issue/issue";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import type {
  GetApiAttendanceIssuesByEmployeeParams,
  JcStackAttendanceCalculationAttendanceIssueFlags as IssueFlagValue,
  JcStackAttendanceCalculationEmployeeIssueSummaryDto as EmployeeIssueDto,
  JcStackAttendanceSettlementPeriodWorkbenchDtoIssueTypeCounts as IssueTypeCounts,
} from "@/api/models";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { useAttendanceGroupOptions, useDepartmentOptions } from "@/components/attendance/lookups";
import { reviewProgressParts } from "@/components/attendance/confirm-review";
import { ROW_ENTRY } from "@/components/attendance/review-progress";
import { ReviewProgress } from "@/components/attendance/review-progress";
import { issueExportUrl } from "@/components/attendance/download";
import { toDateInput } from "@/components/attendance/time";
import { useDurationFormat } from "@/components/attendance/time-format";
import { MultiCombobox } from "@/components/combobox/multi-combobox";
import type { ComboboxOption } from "@/components/combobox/use-combobox-options";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Button } from "@/components/ui/button";
import { Field, FieldLabel } from "@/components/ui/field";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { clampIssueRange } from "@/routes/_layout/_authed/periods/$code/-issue-range";
import { worklistNoRecordVisible } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";
import { ISSUE_TYPES } from "@/routes/_layout/_authed/periods/-workbench";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

/** 一行是「某人在本周期」的聚合，没有自己的主键；补一个永不赋值的 `id` 满足行类型。 */
type EmployeeIssueRow = EmployeeIssueDto & { id?: string };

/** 复核状态三态：留空不筛，"0" 只看还有未复核的，"1" 只看已全部复核的。 */
export type ReviewedFilter = "" | "0" | "1";

/** 多选值在表单里存成逗号分隔字符串而不是数组：`pruneEmpty` 只剔 `""`/`undefined`，
 *  空数组会被算成一个生效中的筛选，让筛选钮的圆点在默认态常亮。 */
export function toIssueTypes(value: unknown): IssueFlagValue[] | undefined {
  if (typeof value !== "string" || value === "") return undefined;
  return value.split(",").map(Number) as IssueFlagValue[];
}

/** 部门、考勤组多选与异常类型同一种存法；选了几个就传几个，没选返回 `undefined`（不筛）。 */
export function toIdList(value: unknown): string[] | undefined {
  if (typeof value !== "string" || value === "") return undefined;
  return value.split(",");
}

/** 按人聚合的端点不认 `Status`（补卡时限是逐日的口径）也不认 `EmployeeId`（一行已经是一个人）。 */
function toEmployeeIssueParams(
  params: ListParams,
  withSchedule: boolean,
  withNoRecord: boolean,
): GetApiAttendanceIssuesByEmployeeParams {
  return {
    IncludeWeComNoRecord: withNoRecord || undefined,
    IncludeOffSchedule: withSchedule || undefined,
    OffScheduleOnly: withSchedule && params.OffScheduleOnly === "1" ? true : undefined,
    Filter: params.Filter ? String(params.Filter) : undefined,
    DepartmentIds: toIdList(params.DepartmentIds),
    AttendanceGroupIds: toIdList(params.AttendanceGroupIds),
    IncludeSubDepartments: params.IncludeSubDepartments !== "0",
    Reviewed: params.Reviewed === "" || params.Reviewed === undefined ? undefined : params.Reviewed === "1",
    IssueTypes: toIssueTypes(params.IssueTypes),
    // 留空时后端给的是「未复核多的在前」，正是逐人复核要的作业顺序，所以不设默认排序
    Sorting: params.Sorting,
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

/** 端点按日期区间查而不认周期号，区间从周期 DTO 拿（同一 query key，命中工作台的缓存）。 */
function usePeriodRange(code: string) {
  const period = useGetApiAttendancePeriodsCode(code);
  return {
    period,
    from: toDateInput(period.data?.dateFrom),
    to: toDateInput(period.data?.dateTo),
  };
}

/** 区间未知时查询必须挂起：`From`/`To` 缺省会被后端当成全量，一眼看去像是本周期的异常。
 *  排序与分页都在服务端做，列头只负责把 `Sorting` 透传下去。 */
function createEmployeeIssueListHook(code: string, withSchedule: boolean, withNoRecord: boolean) {
  return function useEmployeeIssueList(
    params: ListParams,
    options?: { query?: { placeholderData?: typeof keepPreviousData } },
  ) {
    const { period, from: periodFrom, to: periodTo } = usePeriodRange(code);
    const { from, to } = clampIssueRange(periodFrom, periodTo, params);
    const query = useGetApiAttendanceIssuesByEmployee(
      { ...toEmployeeIssueParams(params, withSchedule, withNoRecord), From: from, To: to },
      {
        query: {
          enabled: Boolean(from && to),
          placeholderData: options?.query?.placeholderData,
        },
      },
    );
    return {
      ...query,
      isPending: period.isPending || query.isPending,
      isFetching: period.isFetching || query.isFetching,
      isError: period.isError || query.isError,
      data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
    };
  };
}

/** 有未复核异常的人数。表自己的 totalCount 跟着筛选变，当不了进度。
 *
 *  这个数的分母是「有异常的人」，不是周期里的全部员工——绝大多数人没有异常，从来不进这张表。
 *  它又钉死在 `Reviewed: false`，不随表上的复核筛选走。所以标题两件事都得说到：
 *  是异常，且未复核。少说一件就会被读成「全公司还剩这些人没过」。 */
export function useUnreviewedEmployeeCount(code: string): number | undefined {
  const { from, to } = usePeriodRange(code);
  const query = useGetApiAttendanceIssuesByEmployee(
    { From: from, To: to, Reviewed: false, SkipCount: 0, MaxResultCount: 1 },
    { query: { enabled: Boolean(from && to) } },
  );
  return query.data?.totalCount;
}

/** 工号、姓名、企微账号同格：一行只有一个人，工号是重名时唯一的分辨手段，账号是去企微里找人的抓手，
 *  都是认人用的，不值得各占一列把异常明细挤成两行。姓名是进逐日页的入口。 */
function EmployeeCell(props: {
  code: string;
  employeeId: string | undefined;
  no: string | null | undefined;
  name: string | null | undefined;
  account: string | null | undefined;
}) {
  const { code, employeeId, no, name, account } = props;
  return (
    <div>
      {no ? <span className="text-muted-foreground tabular-nums">{no}</span> : null}
      <span className={cn("font-medium", no && "ml-2")}>
        {employeeId ? (
          <EmployeePeriodLink code={code} employeeId={employeeId} name={name} fill>
            {name}
          </EmployeePeriodLink>
        ) : (
          name
        )}
      </span>
      {account ? <div className="text-xs text-muted-foreground">{account}</div> : null}
    </div>
  );
}

/** 行尾的动作入口。姓名本身也是同一个链接——名字是「这是谁」，行尾那一列是「在这儿动手」。 */
/** 一个人可能同时旷工与缺卡，所以给的是组合而不是单一「主要异常」。按时长计的类型
 *  （旷工、迟到、早退）显示累计时长——天数会把旷工 1 小时读成旷工一整天；其余类型带上
 *  天数才分得出「缺一次卡」和「整月没打卡」。
 *
 *  只摆最重的两类，其余折成「+N」：`ISSUE_TYPES` 本就按分诊代价从重到轻排，被折掉的是最轻的；
 *  全摆出来三类的人会折行，整列行高参差，反而扫不出谁重谁轻。折掉的悬停可见。 */
const VISIBLE_ISSUE_TYPES = 2;

/** 工作台的待办清单把班次不符挪到【排班】列，一件事只说一次。 */
const CALCULATION_TYPES = ISSUE_TYPES.filter((type) => type.bit !== ISSUE_FLAG.ShiftMismatch);
const SHIFT_MISMATCH_TYPE = ISSUE_TYPES.find((type) => type.bit === ISSUE_FLAG.ShiftMismatch)!;

/** 企微没给这个人排考勤的天也照判旷工，只在旁边标一枚；点开专页处理。 */
function NoRecordTag(props: { code: string; row: EmployeeIssueDto }) {
  const L = useLocalization();
  if ((props.row.weComNoRecordDays ?? 0) === 0) return null;
  return (
    <Link
      to="/periods/$code/wecom-no-record"
      params={{ code: props.code }}
      className="rounded-full focus-visible:ring-2 focus-visible:ring-ring"
    >
      <StatusBadge status="info">{L("App::WeComNoRecord:Mark")}</StatusBadge>
    </Link>
  );
}

function IssueBreakdownCell(props: { code: string; row: EmployeeIssueDto; withSchedule: boolean }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  const parts = (props.withSchedule ? CALCULATION_TYPES : ISSUE_TYPES).filter((type) => (type.days(props.row) ?? 0) > 0);
  if (parts.length === 0) return <span className="text-muted-foreground">—</span>;
  const amount = (type: (typeof parts)[number]) => {
    const minutes = type.minutes?.(props.row);
    return minutes ? formatDuration(minutes) : `${type.days(props.row)} ${L("App::UnitDays")}`;
  };
  const rest = parts.slice(VISIBLE_ISSUE_TYPES);
  return (
    <div className="flex items-center gap-1.5 whitespace-nowrap">
      {parts.slice(0, VISIBLE_ISSUE_TYPES).map((type) => (
        <StatusBadge key={type.key} status={type.tone}>
          <span className="tabular-nums">
            {L(type.key)} {amount(type)}
          </span>
        </StatusBadge>
      ))}
      {rest.length > 0 ? (
        <span title={rest.map((type) => `${L(type.key)} ${amount(type)}`).join("、")}>
          <StatusBadge status="neutral" className="[&>span:first-child]:hidden">
            <span className="tabular-nums">+{rest.length}</span>
          </StatusBadge>
        </span>
      ) : null}
      <NoRecordTag code={props.code} row={props.row} />
    </div>
  );
}

/** 【排班】列：只写待处理的天，点开这个人的整月并点亮这一类；只有排班异常的人在【异常】【复核进度】两列写「—」。 */
function ScheduleAnomalyCell(props: { code: string; row: EmployeeIssueDto }) {
  const L = useLocalization();
  const { row } = props;
  const off = row.offSchedulePendingDays ?? 0;
  const mismatch = row.shiftMismatchDays ?? 0;
  if ((off === 0 && mismatch === 0) || !row.employeeId) return <span className="text-muted-foreground">—</span>;
  return (
    <EmployeePeriodLink
      code={props.code}
      employeeId={row.employeeId}
      name={row.employeeName}
      focus={off > 0 ? "offSchedule" : "shiftMismatch"}
      className="hover:no-underline"
    >
      <span className="flex items-center gap-1.5 whitespace-nowrap">
        {off > 0 ? (
          <StatusBadge status="warning">
            <span className="tabular-nums">{L("App::WorklistOffScheduleDays", off)}</span>
          </StatusBadge>
        ) : null}
        {mismatch > 0 ? (
          <StatusBadge status="error">
            <span className="tabular-nums">{L("App::WorklistShiftMismatchDays", mismatch)}</span>
          </StatusBadge>
        ) : null}
      </span>
    </EmployeePeriodLink>
  );
}

/** 进度而不是「已复核 / 未复核」：HR 要的是「这个人还剩几天没看」，一个布尔答不了。 */
function ReviewProgressCell(props: {
  code: string;
  employeeId: string | undefined;
  reviewed: number | undefined;
  confirmed: number | undefined;
  total: number | undefined;
}) {
  const L = useLocalization();
  if ((props.total ?? 0) === 0) return <span className="text-muted-foreground">—</span>;
  const progress = reviewProgressParts(props.reviewed, props.confirmed, props.total);
  // 确认无误的天已含在已复核里，另标出来是让 HR 看得出有多少天是「没改数字」放过去的
  const confirmedNote =
    progress.confirmed > 0 ? (
      <span className="ml-1 text-xs text-muted-foreground">
        {L("App::IssueConfirmedNote", progress.confirmed)}
      </span>
    ) : null;
  const content = (
    <span>
      <ReviewProgress done={progress.reviewed} total={progress.total} />
      {confirmedNote}
    </span>
  );
  if (!props.employeeId) return content;
  return (
    <EmployeePeriodLink code={props.code} employeeId={props.employeeId} className={ROW_ENTRY} label={L("App::WorkbenchWorklistOpen")}>
      {content}
      <ChevronRight width={16} height={16} />
    </EmployeePeriodLink>
  );
}

/** 异常类型多选。值域是 `AttendanceIssueFlags` 的位值，拼成逗号分隔串交给查询表单。 */
export function IssueTypesField(props: { value: string; onChange: (value: string) => void }) {
  const L = useLocalization();
  const options: ComboboxOption[] = ISSUE_TYPES.map((type) => ({
    value: String(type.bit),
    label: L(type.key),
  }));
  return <MultiFilterField label={L("App::IssueTypes")} options={options} {...props} />;
}

/** 查询表单里的多选筛选：值拼成逗号分隔串（原因见 `toIssueTypes`）。 */
export function MultiFilterField(props: {
  label: string;
  options: ComboboxOption[];
  value: string;
  onChange: (value: string) => void;
}) {
  const L = useLocalization();
  const values = props.value === "" ? [] : props.value.split(",");
  return (
    <Field>
      <FieldLabel>{props.label}</FieldLabel>
      <MultiCombobox
        values={values}
        onChange={(next) => props.onChange(next.join(","))}
        options={props.options}
        placeholder={L("App::All")}
      />
    </Field>
  );
}

/** 核算异常页两个视图共用的导出按钮，带上该视图已提交的筛选（不是表单草稿）。
 *  不带 download：错误响应没有 content-disposition，交给浏览器按内容类型展示，而不是存成叫 "export" 的文件。 */
export function IssueExportButton(props: { code: string; filters: Record<string, unknown> }) {
  const L = useLocalization();
  return (
    <PermissionGuard policy={AttendancePermissions.Periods.Export}>
      <Button asChild variant="outline" size="sm">
        <a href={issueExportUrl(props.code, props.filters)}>
          <Download width={14} height={14} />
          {L("App::IssueExport")}
        </a>
      </Button>
    </PermissionGuard>
  );
}

const col = createAbpColumns<EmployeeIssueRow>();

/** 员工格是姓名加账号两行，标准的 40px 行高装不下；这张表单独声明成 52px，仍是声明式行高，不靠内容撑。 */
const tallRow = () => ({ className: "[&>td]:!h-13" });

/** 部门与考勤组是 HR 分诊的两个抓手：同部门的人一起找主管核，同一条规则的人成因往往相同。
 *  列 id 就是发给后端的排序字段名，只有白名单里的字段才开排序；异常明细是几列数字拼出来的
 *  展示列，没有对应字段，开了箭头点下去只会静默落回默认序。 */
function createColumns(code: string, withSchedule: boolean): TableColumnDef<EmployeeIssueRow>[] {
  const schedule: TableColumnDef<EmployeeIssueRow>[] = withSchedule
    ? [
        col.display({
          id: "schedule",
          header: columnHeader("App::WorklistScheduleColumn"),
          cell: ({ row }) => <ScheduleAnomalyCell code={code} row={row.original} />,
        }),
      ]
    : [];
  return [
    {
      // accessorKey 而非 display：TanStack 的 getCanSort 要求列上有 accessorFn，display 列挂
      // enableSorting 也排不了序。列 id 即 accessorKey，正是发给后端的 Sorting 字段名
      accessorKey: "employeeName",
      header: columnHeader("App::SummaryEmployee"),
      meta: CELL_TRIGGER_META,
      cell: ({ row }) => (
        <EmployeeCell
          code={code}
          employeeId={row.original.employeeId}
          no={row.original.employeeNo}
          name={row.original.employeeName}
          account={row.original.weComAccount}
        />
      ),
      enableSorting: true,
    },
    {
      // 三级部门路径会把异常那一列挤出表外；截断留悬停，整条路径在部门筛选里也看得到
      accessorKey: "departmentName",
      header: columnHeader("App::SummaryDepartment"),
      cell: ({ row }) => (
        <span title={row.original.departmentName ?? undefined} className="block max-w-40 truncate">
          {row.original.departmentName}
        </span>
      ),
      enableSorting: true,
    },
    // 组名取区间内覆盖天数最多的那个，与月报快照同一条规则——月中换过组的人
    // 两个页面给出不同的组会被当成 bug
    col.text("attendanceGroupName", "App::SummaryAttendanceGroup", { enableSorting: true }),
    col.display({
      id: "breakdown",
      header: columnHeader("App::DayIssues"),
      cell: ({ row }) => <IssueBreakdownCell code={code} row={row.original} withSchedule={withSchedule} />,
    }),
    ...schedule,
    {
      // 排的是未复核天数——HR 按进度排序想找的是「还剩最多的」，不是分母大的
      accessorKey: "unreviewedDays",
      header: columnHeader("App::IssueReviewProgress"),
      cell: ({ row }) => (
        <ReviewProgressCell
          code={code}
          employeeId={row.original.employeeId}
          reviewed={row.original.reviewedDays}
          confirmed={row.original.confirmedDays}
          total={row.original.issueDays}
        />
      ),
      enableSorting: true,
    },
  ];
}

/** 按人异常表：周期工作台的待办清单与核算异常页的按人视图共用这一张。
 *  两处只差默认筛选——工作台默认只看还有未复核的人，那是「还剩哪些人没处理完」的作业视图。
 *  导出按钮只在核算异常页出：工作台的【导出】菜单已有一份本期全部。 */
/** 从别的页面带进来的筛选初值（查询表单里的字符串形态），只在首帧生效，之后 HR 可以自己改。 */
export interface IssueInitialFilters {
  From?: string;
  To?: string;
  IssueTypes?: string;
}

export function EmployeeIssueTable(props: {
  code: string;
  initialFilters?: IssueInitialFilters;
  defaultReviewed?: ReviewedFilter;
  defaultPageSize?: number;
  exportable?: boolean;
  /** 给了就在表上方出一排按类型的快捷筛选，数字是本周期命中该类的人数（不随表上其他筛选变）。 */
  typeCounts?: IssueTypeCounts;
  /** 工作台的待办清单：并进只有「没排班有打卡」的人，多一列【排班】，快捷筛选分核算异常、排班异常两组。
   *  数字是排班异常页同一份人数（两个胶囊与专页的两个 tab 一一对应）；没有打卡查看权限时不传。 */
  schedule?: { offSchedulePeople: number; shiftMismatchPeople: number };
  /** 工作台的待办清单：【异常】列标出企微无记录的人；人数大于 0 时多一枚去专页的胶囊。 */
  weComNoRecord?: { people: number | undefined };
}) {
  const L = useLocalization();
  const { code } = props;
  const withSchedule = props.schedule !== undefined;
  const withNoRecord = props.weComNoRecord !== undefined;
  const departmentOptions = useDepartmentOptions();
  const attendanceGroupOptions = useAttendanceGroupOptions();

  const service = useMemo(
    () =>
      createCrudService({
        useList: createEmployeeIssueListHook(code, withSchedule, withNoRecord),
        listKey: () => getGetApiAttendanceIssuesByEmployeeQueryKey(),
        policy: AttendancePermissions.Calculation.Default,
        supportsFilter: true,
      }),
    [code, withSchedule, withNoRecord],
  );
  const columns = useMemo(() => createColumns(code, withSchedule), [code, withSchedule]);

  const t = useAbpTable(service, {
    defaultPageSize: props.defaultPageSize ?? 50,
    columns,
    query: {
      defaults: {
        From: props.initialFilters?.From ?? "",
        To: props.initialFilters?.To ?? "",
        IssueTypes: props.initialFilters?.IssueTypes ?? "",
        Reviewed: props.defaultReviewed ?? "",
        DepartmentIds: "",
        IncludeSubDepartments: "",
        AttendanceGroupIds: "",
        OffScheduleOnly: "",
      },
    },
  });

  // 快捷筛选写的是查询表单里同一个字段，面板里的多选与这排按钮看到的始终是一份值。
  // 「没排班有打卡」不是核算异常类型，单独一个字段；两者互斥，选一个清另一个
  const listParams = t.getListParams() as ListParams;
  const activeTypes = String(listParams.IssueTypes ?? "");
  const offScheduleOnly = listParams.OffScheduleOnly === "1";
  const pick = (types: string, offSchedule: boolean) => {
    t.queryForm.setFieldValue("IssueTypes", types);
    t.queryForm.setFieldValue("OffScheduleOnly", offSchedule ? "1" : "");
    void t.submitQuery();
  };
  const counted = (types: typeof ISSUE_TYPES) => types.filter((type) => (props.typeCounts?.[type.name] ?? 0) > 0);
  const quickTypes = counted(withSchedule ? CALCULATION_TYPES : ISSUE_TYPES);
  // 排班异常的胶囊用虚线框，与工作台【异常】卡同一个记号：数字来自排班异常页，不是核算结果
  const chip = (
    key: string,
    label: string,
    count: number | undefined,
    active: boolean,
    onClick: () => void,
    dashed = false,
  ) => (
    <Button
      key={key}
      size="sm"
      variant={active ? "secondary" : "outline"}
      aria-pressed={active}
      className={cn("rounded-full", dashed && !active && "border-dashed border-ring/60 dark:border-ring/60")}
      onClick={onClick}
    >
      {label}
      {count === undefined ? null : <span className="text-muted-foreground tabular-nums">{count}</span>}
    </Button>
  );
  const typeChip = (
    type: (typeof ISSUE_TYPES)[number],
    label = L(type.key),
    count = props.typeCounts?.[type.name],
    dashed = false,
  ) => {
    const active = !offScheduleOnly && activeTypes === String(type.bit);
    return chip(type.key, label, count, active, () => pick(active ? "" : String(type.bit), false), dashed);
  };
  // 一组（分隔线 + 组名 + 胶囊）整体折行，组名不会和它的胶囊分到两行
  const group = (key: string, children: ReactNode) => (
    <span key={key} className="inline-flex flex-wrap items-center gap-2">
      <span aria-hidden className="mx-1 h-4 w-px bg-border" />
      <span className="text-xs text-muted-foreground">{L(key)}</span>
      {children}
    </span>
  );

  // 只是去专页的入口，不筛这张表，所以是链接而不是可按下的胶囊
  const noRecordPeople = props.weComNoRecord?.people;
  const showFilters = props.typeCounts !== undefined && (quickTypes.length > 0 || props.schedule !== undefined);
  const showNoRecord = worklistNoRecordVisible(noRecordPeople);
  const noRecordGroup = showNoRecord
    ? group(
        "App::WorklistGroupWeCom",
        <Button
          asChild
          size="sm"
          variant="outline"
          className="rounded-full border-dashed border-ring/60 dark:border-ring/60"
        >
          <Link to="/periods/$code/wecom-no-record" params={{ code }}>
            {L("App::WeComNoRecord:Mark")}
            <span className="text-muted-foreground tabular-nums">{noRecordPeople}</span>
          </Link>
        </Button>,
      )
    : null;

  return (
    <div className="space-y-3">
      {showNoRecord || showFilters ? (
        <div className="flex flex-wrap items-center gap-2">
          {showFilters
            ? chip("all", L("App::All"), undefined, activeTypes === "" && !offScheduleOnly, () => pick("", false))
            : null}
          {showFilters && props.schedule ? (
            <>
              {group("App::WorklistGroupCalculation", quickTypes.map((type) => typeChip(type)))}
              {group("App::WorklistGroupSchedule", [
                chip(
                  "offSchedule",
                  L("App::ScheduleAnomaly:OffSchedule"),
                  props.schedule.offSchedulePeople,
                  offScheduleOnly,
                  () => pick("", !offScheduleOnly),
                  true,
                ),
                typeChip(SHIFT_MISMATCH_TYPE, L("App::ScheduleAnomaly:ShiftMismatch"), props.schedule.shiftMismatchPeople, true),
              ])}
            </>
          ) : (
            quickTypes.map((type) => typeChip(type))
          )}
          {noRecordGroup}
        </div>
      ) : null}
    <t.Table empty={L("App::IssueEmployeeEmpty")} rowProps={tallRow}>
      <t.QueryForm>
        <t.queryForm.AppField name="From">
          {(field) => <field.DateField label={L("App::DateFrom")} />}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="To">
          {(field) => <field.DateField label={L("App::DateTo")} />}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="IssueTypes">
          {(field) => <IssueTypesField value={field.state.value} onChange={field.handleChange} />}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="Reviewed">
          {(field) => (
            <field.SelectField
              label={L("App::IssueReviewed")}
              options={[
                { value: "", label: L("App::IssueReviewedAll") },
                { value: "0", label: L("App::IssueHasUnreviewed") },
                { value: "1", label: L("App::IssueAllReviewed") },
              ]}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="DepartmentIds">
          {(field) => (
            <MultiFilterField
              label={L("App::SummaryDepartment")}
              options={departmentOptions}
              value={field.state.value}
              onChange={field.handleChange}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="IncludeSubDepartments">
          {(field) => (
            <field.SelectField
              label={L("App::SummaryDepartmentScope")}
              options={[
                { value: "", label: L("App::SummaryIncludeSubDepartments") },
                { value: "0", label: L("App::SummaryOnlyThisDepartment") },
              ]}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="AttendanceGroupIds">
          {(field) => (
            <MultiFilterField
              label={L("App::AssignmentGroup")}
              options={attendanceGroupOptions}
              value={field.state.value}
              onChange={field.handleChange}
            />
          )}
        </t.queryForm.AppField>
      </t.QueryForm>

      {props.exportable ? (
        <t.Toolbar>
          <IssueExportButton code={code} filters={t.getListParams()} />
        </t.Toolbar>
      ) : null}
    </t.Table>
    </div>
  );
}
