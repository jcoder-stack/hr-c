import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { useParams } from "@tanstack/react-router";
import { useMemo } from "react";
import {
  getGetApiAttendancePeriodsCodeAdjustedRequestsQueryKey,
  useGetApiAttendancePeriodsCodeAdjustedRequests,
} from "@/api/endpoints/adjusted-request/adjusted-request";
import type {
  GetApiAttendancePeriodsCodeAdjustedRequestsParams,
  JcStackAttendanceSettlementAdjustedRequestDto as AdjustedRequestDto,
} from "@/api/models";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { useDepartmentOptions } from "@/components/attendance/lookups";
import { adjustedRowReason, requestKindLabel } from "@/components/attendance/request-adjustment";
import { toDateInput } from "@/components/attendance/time";
import { useHoursFormat } from "@/components/attendance/time-format";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { AttendancePermissions } from "@/permissions";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

/** 一行是某张申请在某一天被折算的结果，没有主键；补一个永不赋值的可选 `id` 满足 `createCrudService` 的行类型。 */
type AdjustedRow = AdjustedRequestDto & { id?: string };

/** 与后端 `AdjustedRequestCategory` 的整数值一致。 */
const CATEGORY = { Adjusted: "0", Fragmented: "1" } as const;

/** `IncludeSubDepartments` 用三态字符串：留空为默认（含下级），`"0"` 只看本部门。
 *  `pruneEmpty` 只剔 `""`，写成布尔默认值会让筛选计数在默认态就显示 1。 */
function toParams(params: ListParams): GetApiAttendancePeriodsCodeAdjustedRequestsParams {
  return {
    Filter: params.Filter ? String(params.Filter) : undefined,
    DepartmentId: params.DepartmentId ? String(params.DepartmentId) : undefined,
    IncludeSubDepartments: params.IncludeSubDepartments !== "0",
    Category:
      params.Category === CATEGORY.Adjusted
        ? 0
        : params.Category === CATEGORY.Fragmented
          ? 1
          : undefined,
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

/** 端点自己分页，总数用后端的 `totalCount`——表格页脚据此翻页。 */
function createAdjustedListHook(code: string) {
  return function useAdjustedList(
    params: ListParams,
    options?: { query?: { placeholderData?: typeof keepPreviousData } },
  ) {
    const query = useGetApiAttendancePeriodsCodeAdjustedRequests(code, toParams(params), {
      query: { placeholderData: options?.query?.placeholderData },
    });
    return {
      ...query,
      data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
    };
  };
}

/** 姓名带日期打开逐日弹层，直接展开那天的当日详情。列定义在模块级，路径参数由单元格向路由要。 */
function EmployeeCell(props: { row: AdjustedRow }) {
  const { code } = useParams({ from: "/_layout/_authed/periods/$code/leave-review" });
  const { employeeId, employeeName, date } = props.row;
  if (!employeeId) return <span>{employeeName}</span>;
  return (
    <EmployeePeriodLink code={code} employeeId={employeeId} date={toDateInput(date)} name={employeeName} fill>
      {employeeName}
    </EmployeePeriodLink>
  );
}

function KindCell(props: { row: AdjustedRow }) {
  const L = useLocalization();
  return <span>{requestKindLabel(props.row.kind, props.row.leaveType, L)}</span>;
}

function MinutesCell(props: { minutes: number | undefined }) {
  const formatDuration = useHoursFormat();
  return <span className="whitespace-nowrap tabular-nums">{formatDuration(props.minutes)}</span>;
}

function ReasonCell(props: { row: AdjustedRow }) {
  const L = useLocalization();
  return <span>{adjustedRowReason(props.row, L) ?? "—"}</span>;
}

const col = createAbpColumns<AdjustedRow>();

/** 后端没有排序参数，全部列关掉排序，不给点了不动的箭头。 */
const columns: TableColumnDef<AdjustedRow>[] = [
  col.display({
    id: "employee",
    header: columnHeader("App::SummaryEmployee"),
    meta: CELL_TRIGGER_META,
    cell: ({ row }) => <EmployeeCell row={row.original} />,
  }),
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  col.text("departmentName", "App::SummaryDepartment", { enableSorting: false }),
  col.text("date", "App::DayDate", {
    enableSorting: false,
    cell: ({ row }) => (
      <span className="whitespace-nowrap tabular-nums">{toDateInput(row.original.date)}</span>
    ),
  }),
  col.display({
    id: "kind",
    header: columnHeader("App::AdjustedRequestKind"),
    cell: ({ row }) => <KindCell row={row.original} />,
  }),
  col.display({
    id: "rawMinutes",
    header: columnHeader("App::AdjustedRequestInShift"),
    meta: { align: "right" },
    cell: ({ row }) => <MinutesCell minutes={row.original.rawMinutes} />,
  }),
  col.display({
    id: "effectiveMinutes",
    header: columnHeader("App::AdjustedRequestEffective"),
    meta: { align: "right" },
    cell: ({ row }) => <MinutesCell minutes={row.original.effectiveMinutes} />,
  }),
  col.display({
    id: "reason",
    header: columnHeader("App::AdjustedRequestReason"),
    cell: ({ row }) => <ReasonCell row={row.original} />,
  }),
];

/** 假勤对比确认的「折算提醒」页签：被申请口径（起步、取整）改过时长、或起止时刻零碎的假勤，只列出供核对。 */
export function AdjustedRequestsTab(props: { code: string }) {
  const L = useLocalization();
  const { code } = props;
  const departmentOptions = useDepartmentOptions();

  const service = useMemo(
    () =>
      createCrudService({
        useList: createAdjustedListHook(code),
        listKey: () => getGetApiAttendancePeriodsCodeAdjustedRequestsQueryKey(code),
        policy: AttendancePermissions.Periods.Default,
        supportsFilter: true,
      }),
    [code],
  );

  const t = useAbpTable(service, {
    defaultPageSize: 50,
    columns,
    query: { defaults: { DepartmentId: "", IncludeSubDepartments: "", Category: "" } },
  });

  return (
    <div className="space-y-3">
      <p className="text-sm text-muted-foreground">{L("App::AdjustedRequestsHint")}</p>
      <t.Table empty={L("App::AdjustedRequestsEmpty")}>
        <t.QueryForm>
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

          <t.queryForm.AppField name="Category">
            {(field) => (
              <field.SelectField
                label={L("App::AdjustedRequestCategory")}
                options={[
                  { value: "", label: L("App::All") },
                  { value: CATEGORY.Adjusted, label: L("App::AdjustedRequestCategoryAdjusted") },
                  { value: CATEGORY.Fragmented, label: L("App::AdjustedRequestCategoryFragmented") },
                ]}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>
    </div>
  );
}
