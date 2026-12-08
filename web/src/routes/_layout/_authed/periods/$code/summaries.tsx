import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { Download } from "lucide-react";
import { type ReactNode, useMemo, useState } from "react";
import {
  getGetApiAttendancePeriodsCodeSummariesQueryKey,
  useGetApiAttendancePeriodsCodeSummaries,
} from "@/api/endpoints/period-summary/period-summary";
import type {
  GetApiAttendancePeriodsCodeSummariesParams,
  JcStackAttendanceSettlementEmployeePeriodSummaryDto as SummaryDto,
} from "@/api/models";
import { PermissionGuard } from "@jcoder-stack/abp-react/react";
import { requirePermission } from "@/auth";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { Button } from "@/components/ui/button";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import {
  loadEmployeeOptions,
  useAttendanceGroupOptions,
  useDepartmentOptions,
} from "@/components/attendance/lookups";
import { isManualSettlement } from "@/components/attendance/settlement-mode";
import { SettlementModeCell } from "@/components/attendance/settlement-mode-cell";
import { formatDays } from "@/components/attendance/time";
import { useDurationFormat, useHoursFormat } from "@/components/attendance/time-format";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { ExportSummariesDialog } from "@/routes/_layout/_authed/periods/$code/-export-dialog";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

export const Route = createFileRoute("/_layout/_authed/periods/$code/summaries")({
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: SummariesPage,
});

/** 查询表单的值全是字符串，端点参数各有类型；逐字段收窄而不是整体 cast，
 *  漏字段时编译期就能看见。`Sorting`/`SkipCount`/`MaxResultCount` 与 ABP 分页协议同名，原样透传。
 *  `IncludeSubDepartments` 在表单里是三态字符串而非布尔：布尔默认值逃不过 `pruneEmpty`（只剔
 *  `""`/`undefined`），筛选计数会在默认态就显示 1；用空串代表默认才会被剔掉，非默认值 `"0"` 才映射为 false。 */
function toSummaryParams(params: ListParams): GetApiAttendancePeriodsCodeSummariesParams {
  return {
    EmployeeId: params.EmployeeId ? String(params.EmployeeId) : undefined,
    Filter: params.Filter ? String(params.Filter) : undefined,
    DepartmentId: params.DepartmentId ? String(params.DepartmentId) : undefined,
    IncludeSubDepartments: params.IncludeSubDepartments !== "0",
    AttendanceGroupId: params.AttendanceGroupId ? String(params.AttendanceGroupId) : undefined,
    // 同上的三态约定，只是这两个开关只有「开」一个非默认值："1" 才发，留空一律不筛。
    OnlyWithIssues: params.OnlyWithIssues === "1" ? true : undefined,
    OnlyUnreviewed: params.OnlyUnreviewed === "1" ? true : undefined,
    Sorting: params.Sorting,
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

/** `code` 是路径参数，hook 提不到模块级：按 `code` 造一个。返回值归一成 `PagedResult` 形状，
 *  与配置异常页同样的处理。 */
function createSummaryListHook(code: string) {
  return function useSummaryList(
    params: ListParams,
    options?: { query?: { placeholderData?: typeof keepPreviousData } },
  ) {
    const query = useGetApiAttendancePeriodsCodeSummaries(code, toSummaryParams(params), {
      query: { placeholderData: options?.query?.placeholderData },
    });
    return {
      ...query,
      data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
    };
  };
}

/** 姓名是看逐日的入口（FE-D11：月报看出异常，点开看这个月每天怎么算的），弹层打开不离开月报。 */
function EmployeeCell(props: {
  employeeId: string | undefined;
  no: string | null | undefined;
  name: string | null | undefined;
}) {
  const { employeeId, no, name } = props;
  // 列定义要留在模块级（引用稳定），路径参数取不到，由单元格自己向路由要。
  const { code } = Route.useParams();
  return (
    <div>
      {no ? <span className="text-muted-foreground tabular-nums">{no}</span> : null}
      {employeeId ? (
        <EmployeePeriodLink code={code} employeeId={employeeId} name={name} className={cn(no && "ml-2")} fill>
          {name}
        </EmployeePeriodLink>
      ) : (
        <span className={no ? "ml-2" : undefined}>{name}</span>
      )}
    </div>
  );
}

/** 次数与时长并排：只看次数分不出「迟到 3 次共 5 分钟」和「迟到 3 次共 3 小时」。
 *  两个数字挨着会连读成一个，所以各自带单位再用间隔号分开。 */
function CountWithMinutes(props: { count: number | undefined; minutes: number | undefined }) {
  const L = useLocalization();
  const formatDuration = useDurationFormat();
  return (
    <span>
      {props.count ?? 0} {L("App::UnitTimes")} ·{" "}
      <span className="text-muted-foreground">{formatDuration(props.minutes)}</span>
    </span>
  );
}

/** 括号里是天数的换算，不是第二个指标；与员工页的旷工卡同一写法。 */
function DaysWithDuration(props: { days: number | undefined; minutes: number | undefined }) {
  const formatDuration = useHoursFormat();
  if (!props.days) return <span>{formatDays(props.days)}</span>;
  return (
    <span className="whitespace-nowrap">
      {formatDays(props.days)}（{formatDuration(props.minutes)}）
    </span>
  );
}

const col = createAbpColumns<SummaryDto>();

type NumericKey = {
  [K in keyof SummaryDto]-?: NonNullable<SummaryDto[K]> extends number ? K : never;
}[keyof SummaryDto];

/** 数值列一律 `accessorKey` 而非 display：TanStack 的 `getCanSort` 要求列上有 accessorFn，
 *  display 列挂 `enableSorting` 也排不了序。列 id 即 accessorKey，正是发给后端的 `Sorting` 字段名。 */
function numericColumn(
  key: NumericKey,
  label: string,
  cell: (row: SummaryDto) => ReactNode,
  enableSorting = false,
): TableColumnDef<SummaryDto> {
  return {
    accessorKey: key,
    header: columnHeader(label),
    meta: { align: "right" },
    // 人工核算行的数字字段是后端塞的零值，不是真实核算结果，一律留空以免误读成「零缺勤」。
    cell: ({ row }) =>
      isManualSettlement(row.original.settlementMode) ? (
        <span className="text-muted-foreground">—</span>
      ) : (
        cell(row.original)
      ),
    enableSorting,
  };
}

const daysColumn = (key: NumericKey, label: string, enableSorting = false) =>
  numericColumn(key, label, (row) => formatDays(row[key]), enableSorting);

/** 后端仓储只认 IssueDays / AbsentDays / LateCount / EarlyLeaveCount / ActualWorkDays / EmployeeId
 *  后端白名单里的字段才排得动，其余一律静默回落到默认排序。开在别的列上等于给 HR 一个
 *  点了不动的箭头；EmployeeId 是 GUID，排出来的顺序对人没有意义，也不开。 */
const columns: TableColumnDef<SummaryDto>[] = [
  col.display({
    id: "employee",
    header: columnHeader("App::SummaryEmployee"),
    meta: CELL_TRIGGER_META,
    cell: ({ row }) => (
      <EmployeeCell
        employeeId={row.original.employeeId}
        no={row.original.employeeNo}
        name={row.original.employeeName}
      />
    ),
  }),
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  // 部门与考勤组是 HR 做核算分析的两个抓手，汇总行上有这两列的快照，服务端排得动
  col.text("departmentName", "App::SummaryDepartment", { enableSorting: true }),
  col.text("attendanceGroupName", "App::SummaryAttendanceGroup", { enableSorting: true }),
  col.display({
    id: "settlementMode",
    header: columnHeader("App::SettlementMode"),
    cell: ({ row }) => <SettlementModeCell value={row.original.settlementMode} />,
    enableSorting: false,
  }),
  daysColumn("scheduledDays", "App::SummaryScheduledDays"),
  daysColumn("calculatedDays", "App::SummaryCalculatedDays"),
  daysColumn("issueDays", "App::SummaryIssueDays", true),
  daysColumn("actualWorkDays", "App::SummaryActualWorkDays", true),
  daysColumn("shiftMismatchPendingDays", "App::SummaryShiftMismatchPendingDays", true),
  // 读取时现算、不落库，后端排不动
  daysColumn("offSchedulePunchDays", "App::SummaryOffSchedulePunchDays"),
  daysColumn("absentDays", "App::SummaryAbsentDays", true),
  numericColumn("leaveDays", "App::SummaryLeaveDays", (row) => (
    <DaysWithDuration days={row.leaveDays} minutes={row.leaveMinutes} />
  )),
  daysColumn("outingDays", "App::SummaryOutingDays"),
  daysColumn("businessTripDays", "App::SummaryBusinessTripDays"),
  numericColumn(
    "lateCount",
    "App::SummaryLate",
    (row) => <CountWithMinutes count={row.lateCount} minutes={row.lateMinutes} />,
    true,
  ),
  numericColumn(
    "earlyLeaveCount",
    "App::SummaryEarlyLeave",
    (row) => <CountWithMinutes count={row.earlyLeaveCount} minutes={row.earlyLeaveMinutes} />,
    true,
  ),
  numericColumn("missingCheckInCount", "App::SummaryMissingPunch", (row) => (
    <span>
      {row.missingCheckInCount ?? 0} / {row.missingCheckOutCount ?? 0}
    </span>
  )),
  numericColumn("makeupCount", "App::SummaryMakeupCount", (row) => (
    <span>{row.makeupCount ?? 0}</span>
  )),
];

/** 分钟 ÷ 60 保留 2 位。加班取核对结果，没开统计加班的组也可能有按申请记的加班，所以这一列总在。 */
const overtimeColumn = numericColumn("overtimeMinutes", "App::SummaryOvertimeHours", (row) => (
  <span className="tabular-nums">{(Math.round(((row.overtimeMinutes ?? 0) / 60) * 100) / 100).toFixed(2)}</span>
));
const summaryColumns: TableColumnDef<SummaryDto>[] = (() => {
  const at = columns.findIndex((column) => "accessorKey" in column && column.accessorKey === "actualWorkDays");
  return [...columns.slice(0, at + 1), overtimeColumn, ...columns.slice(at + 1)];
})();

function SummariesPage() {
  const L = useLocalization();
  const { code } = Route.useParams();
  const departmentOptions = useDepartmentOptions();
  const attendanceGroupOptions = useAttendanceGroupOptions();

  const service = useMemo(
    () =>
      createCrudService({
        useList: createSummaryListHook(code),
        listKey: () => getGetApiAttendancePeriodsCodeSummariesQueryKey(code),
        policy: AttendancePermissions.Periods.Default,
        supportsFilter: true,
      }),
    [code],
  );

  const t = useAbpTable(service, {
    // 349 人的月报默认 10 行要翻 35 页，HR 是在里面找人不是逐页读
    defaultPageSize: 50,
    columns: summaryColumns,
    query: {
      defaults: {
        OnlyWithIssues: "",
        OnlyUnreviewed: "",
        EmployeeId: "",
        DepartmentId: "",
        IncludeSubDepartments: "",
        AttendanceGroupId: "",
      },
    },
  });

  // 只在打开时挂载：常驻会让每次进月报都去拉部门与考勤组。与工作台那处同一理由。
  const [exportOpen, setExportOpen] = useState(false);

  return (
    <section className="space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::Summaries")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">{code}</p>
        </div>
        <div className="flex items-center gap-4">
          {/* 导出就在这一页。同一周期下「配置异常」「人工纠正」都能导出，条目最多的月报反而只能
              回工作台去导——那不是「还没做」，是这一页漏了。对话框复用工作台那个，范围选择一致。 */}
          <PermissionGuard policy={AttendancePermissions.Periods.Export}>
            <Button type="button" variant="outline" size="sm" onClick={() => setExportOpen(true)}>
              <Download width={14} height={14} />
              {L("App::ExportSummariesDialogTitle")}
            </Button>
          </PermissionGuard>
          <Link
            to="/periods/$code"
            params={{ code }}
            className="text-sm text-muted-foreground underline-offset-4 hover:underline"
          >
            {L("App::BackToWorkbench")}
          </Link>
        </div>
      </div>

      {exportOpen ? (
        <ExportSummariesDialog code={code} open onOpenChange={setExportOpen} />
      ) : null}

      <t.Table
        empty={
          <span>
            {L("App::SummaryEmpty")}{" "}
            <Link to="/periods/$code" params={{ code }} className="underline underline-offset-4">
              {L("App::BackToWorkbench")}
            </Link>
          </span>
        }
      >
        <t.QueryForm>
          {/* 月报有两种用法：出给薪资要全量，复核找人只要那几十个人——两个开关是后者的入口 */}
          <t.queryForm.AppField name="OnlyWithIssues">
            {(field) => (
              <field.SelectField
                label={L("App::SummaryIssueScope")}
                options={[
                  { value: "", label: L("App::SummaryIssueScopeAll") },
                  { value: "1", label: L("App::SummaryOnlyWithIssues") },
                ]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="OnlyUnreviewed">
            {(field) => (
              <field.SelectField
                label={L("App::SummaryReviewScope")}
                options={[
                  { value: "", label: L("App::SummaryReviewScopeAll") },
                  { value: "1", label: L("App::SummaryOnlyUnreviewed") },
                ]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="DepartmentId">
            {(field) => (
              <field.ComboboxField
                label={L("App::SummaryDepartment")}
                options={departmentOptions}
                placeholder={L("App::All")}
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

          <t.queryForm.AppField name="AttendanceGroupId">
            {(field) => (
              <field.ComboboxField
                label={L("App::SummaryAttendanceGroup")}
                options={attendanceGroupOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="EmployeeId">
            {(field) => (
              <field.ComboboxField
                label={L("App::SummaryEmployee")}
                loadOptions={loadEmployeeOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>
    </section>
  );
}
