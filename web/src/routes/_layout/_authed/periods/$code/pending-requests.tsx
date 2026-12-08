import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useMemo, useState } from "react";
import {
  getGetApiAttendanceBusinessTripRequestsQueryKey,
  useGetApiAttendanceBusinessTripRequests,
} from "@/api/endpoints/business-trip-request/business-trip-request";
import {
  getGetApiAttendanceLeaveRequestsQueryKey,
  useGetApiAttendanceLeaveRequests,
} from "@/api/endpoints/leave-request/leave-request";
import {
  getGetApiAttendanceMakeupRequestsQueryKey,
  useGetApiAttendanceMakeupRequests,
} from "@/api/endpoints/makeup-request/makeup-request";
import {
  getGetApiAttendanceOutingRequestsQueryKey,
  useGetApiAttendanceOutingRequests,
} from "@/api/endpoints/outing-request/outing-request";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import type {
  JcStackAttendanceRequestBusinessTripRequestDto as BusinessTripRequestDto,
  JcStackAttendanceRequestLeaveRequestDto as LeaveRequestDto,
  JcStackAttendanceRequestMakeupRequestDto as MakeupRequestDto,
  JcStackAttendanceRequestOutingRequestDto as OutingRequestDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { makeRequestListHook } from "@/components/attendance/request-list";
import { toDateInput } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import {
  firstPendingKind,
  PENDING,
  PENDING_KIND_LABELS,
  PENDING_KINDS,
  type PendingKind,
  usePendingRequests,
} from "@/routes/_layout/_authed/periods/$code/-pending-requests";
import {
  approvalCommentColumn,
  businessTripColumns,
  leaveColumns,
  makeupColumns,
  outingColumns,
} from "@/routes/_layout/_authed/requests/-request-columns";

/** 页面要读周期的起止日，所以除申请外还要周期权限。 */
export const Route = createFileRoute("/_layout/_authed/periods/$code/pending-requests")({
  beforeLoad: requirePermission([
    AttendancePermissions.Periods.Default,
    AttendancePermissions.Requests.Default,
  ]),
  component: PendingRequestsPage,
});

/** 列沿用【申请】页同类 tab（含状态），末尾加审批意见（企微审批流程原文，看得出卡在谁那里）。 */
const COLUMNS = {
  leave: [
    ...leaveColumns,
    approvalCommentColumn(createAbpColumns<LeaveRequestDto>()),
  ],
  outing: [
    ...outingColumns,
    approvalCommentColumn(createAbpColumns<OutingRequestDto>()),
  ],
  "business-trip": [
    ...businessTripColumns,
    approvalCommentColumn(createAbpColumns<BusinessTripRequestDto>()),
  ],
  makeup: [
    ...makeupColumns,
    approvalCommentColumn(createAbpColumns<MakeupRequestDto>()),
  ],
};

type EndpointParams = Parameters<typeof useGetApiAttendanceLeaveRequests>[0];
type EndpointOptions = {
  query: { enabled: boolean; placeholderData?: typeof keepPreviousData };
};

/** 区间与状态由页面定死，表格只带关键字与分页。 */
function createPendingListHook<TDto extends { id?: string }>(
  useEndpoint: (
    params: EndpointParams,
    options: EndpointOptions,
  ) => ReturnType<Parameters<typeof makeRequestListHook<TDto>>[0]>,
  from: string,
  to: string,
) {
  return makeRequestListHook<TDto>(
    (params, options) => useEndpoint({ ...params, Status: PENDING }, options),
    (params: ListParams) => ({
      query: {
        Filter: params.Filter ? String(params.Filter) : undefined,
        From: from,
        To: to,
        SkipCount: params.SkipCount,
        MaxResultCount: params.MaxResultCount,
      },
      ready: from !== "" && to !== "",
    }),
  );
}

function PendingTable(props: {
  kind: PendingKind;
  from: string;
  to: string;
}) {
  const L = useLocalization();
  const service = useMemo(() => createPendingService(props.kind, props.from, props.to), [
    props.kind,
    props.from,
    props.to,
  ]);
  const t = useAbpTable(service, {
    defaultPageSize: 50,
    columns: COLUMNS[props.kind] as TableColumnDef<{ id?: string }>[],
  });
  return <t.Table empty={L("App::PendingRequests:Empty")} pageSizes={[20, 50, 100, 200]} />;
}

/** 四类端点的入参形状一致；按 tab 选端点与列表键，列定义取模块级常量，引用稳定。 */
function createPendingService(kind: PendingKind, from: string, to: string) {
  const policy = AttendancePermissions.Requests.Default;
  switch (kind) {
    case "leave":
      return createCrudService({
        useList: createPendingListHook<LeaveRequestDto>(
          (params, options) => useGetApiAttendanceLeaveRequests(params, options),
          from,
          to,
        ),
        listKey: getGetApiAttendanceLeaveRequestsQueryKey,
        policy,
        supportsFilter: true,
      });
    case "outing":
      return createCrudService({
        useList: createPendingListHook<OutingRequestDto>(
          (params, options) => useGetApiAttendanceOutingRequests(params, options),
          from,
          to,
        ),
        listKey: getGetApiAttendanceOutingRequestsQueryKey,
        policy,
        supportsFilter: true,
      });
    case "business-trip":
      return createCrudService({
        useList: createPendingListHook<BusinessTripRequestDto>(
          (params, options) => useGetApiAttendanceBusinessTripRequests(params, options),
          from,
          to,
        ),
        listKey: getGetApiAttendanceBusinessTripRequestsQueryKey,
        policy,
        supportsFilter: true,
      });
    case "makeup":
      return createCrudService({
        useList: createPendingListHook<MakeupRequestDto>(
          (params, options) => useGetApiAttendanceMakeupRequests(params, options),
          from,
          to,
        ),
        listKey: getGetApiAttendanceMakeupRequestsQueryKey,
        policy,
        supportsFilter: true,
      });
  }
}

function PendingRequestsPage() {
  const { code } = Route.useParams();
  return <PendingRequests key={code} code={code} />;
}

function PendingRequests({ code }: { code: string }) {
  const L = useLocalization();
  const period = useGetApiAttendancePeriodsCode(code).data;
  const from = toDateInput(period?.dateFrom);
  const to = toDateInput(period?.dateTo);
  const pending = usePendingRequests(period?.dateFrom, period?.dateTo);
  // 用户点过的 tab 优先；没点过时停在第一类有单的上面，角标数据到之前先不定
  const [picked, setPicked] = useState<PendingKind | null>(null);
  const tab = picked ?? (pending.ready ? firstPendingKind(pending.totals) : null);

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::PendingRequests:Title")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">
            {code}
            {from && to ? ` · ${L("App::PendingRequests:Range", from, to)}` : null}
          </p>
        </div>
        <Link
          to="/periods/$code"
          params={{ code }}
          className="text-sm text-muted-foreground underline-offset-4 hover:underline"
        >
          {L("App::BackToWorkbench")}
        </Link>
      </div>

      <p className="text-sm text-muted-foreground">{L("App::PendingRequests:Rule")}</p>

      {!period || (!pending.ready && !pending.isError) ? (
        <Skeleton className="h-40 w-full" />
      ) : (
        <Tabs
          value={tab ?? "leave"}
          onValueChange={(value) => setPicked(value as PendingKind)}
        >
          <TabsList variant="line">
            {PENDING_KINDS.map((kind) => {
              const count = pending.ready ? pending.totals[kind] : 0;
              return (
                <TabsTrigger key={kind} value={kind} className="gap-1.5">
                  {L(PENDING_KIND_LABELS[kind])}
                  {count > 0 ? (
                    <StatusBadge status="warning" className="tabular-nums">
                      {count}
                    </StatusBadge>
                  ) : null}
                </TabsTrigger>
              );
            })}
          </TabsList>
          {PENDING_KINDS.map((kind) => (
            <TabsContent key={kind} value={kind}>
              <PendingTable kind={kind} from={from} to={to} />
            </TabsContent>
          ))}
        </Tabs>
      )}
    </section>
  );
}
