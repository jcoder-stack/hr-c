import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useMemo } from "react";
import {
  getGetApiAttendancePeriodsQueryKey,
  useGetApiAttendancePeriods,
} from "@/api/endpoints/period/period";
import type { JcStackAttendanceSettlementPeriodDto } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService } from "@/components/abp/crud/crud-service";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns, dateOnly } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { AttendancePermissions } from "@/permissions";
import { PeriodStatusCell } from "@/routes/_layout/_authed/periods/-period-status-cell";
import {
  PERIOD_STATUS_KEYS,
  sortPeriodsByDateFromDesc,
} from "@/routes/_layout/_authed/periods/-periods";

export const Route = createFileRoute("/_layout/_authed/periods/")({
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: PeriodsPage,
});

/** 端点不支持区间过滤（`from`/`to` 均可空），也不需要按员工查——这里始终发空查询取全量。
 *  端点返回不分页的 `ListResultDto`，按 `dateFrom` 倒序排好后再按 SkipCount/MaxResultCount
 *  客户端切片喂给 `useAbpTable`，否则页脚翻页不动数据。 */
function usePeriodList(params: ListParams) {
  const query = useGetApiAttendancePeriods({}, { query: {} });
  const items = useMemo(() => sortPeriodsByDateFromDesc(query.data?.items ?? []), [query.data]);
  const skip = params.SkipCount;
  const take = params.MaxResultCount;
  const pageItems = useMemo(() => items.slice(skip, skip + take), [items, skip, take]);
  return { ...query, data: { items: pageItems, totalCount: items.length } };
}

const periodService = createCrudService({
  useList: usePeriodList,
  listKey: getGetApiAttendancePeriodsQueryKey,
  policy: AttendancePermissions.Periods.Default,
  supportsFilter: false,
});

const col = createAbpColumns<JcStackAttendanceSettlementPeriodDto>();
const columns = [
  col.text("code", "App::PeriodCode", { enableSorting: false }),
  col.display({
    id: "range",
    header: columnHeader("App::PeriodRange"),
    cell: ({ row }) => {
      const from = dateOnly(row.original.dateFrom);
      const to = dateOnly(row.original.dateTo);
      if (!from && !to) return null;
      return (
        <span className="tabular-nums">
          {from} – {to}
        </span>
      );
    },
  }),
  col.enum("status", "App::PeriodStatus", {
    map: PERIOD_STATUS_KEYS,
    cell: ({ row }) => <PeriodStatusCell status={row.original.status} />,
    enableSorting: false,
  }),
  col.display({
    id: "summarizedEmployees",
    header: columnHeader("App::PeriodSummarizedEmployees"),
    cell: ({ row }) => (
      <span className="tabular-nums">{row.original.summarizedEmployees ?? 0}</span>
    ),
  }),
  col.display({
    id: "workbench",
    header: columnHeader("App::PeriodWorkbench"),
    cell: ({ row }) => {
      const code = row.original.code;
      if (!code) return null;
      return (
        <Link
          to="/periods/$code"
          params={{ code }}
          className="text-primary underline-offset-4 hover:underline"
        >
          <PeriodOpenWorkbenchLabel />
        </Link>
      );
    },
  }),
];

function PeriodOpenWorkbenchLabel() {
  const L = useLocalization();
  return <>{L("App::PeriodOpenWorkbench")}</>;
}

function PeriodsPage() {
  const L = useLocalization();
  const t = useAbpTable(periodService, { columns });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Periods")}</h1>
      <t.Table />
    </section>
  );
}
