import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import { useCallback, useEffect, useRef, useState } from "react";
import { z } from "zod";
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
import { requirePermission } from "@/auth";
import type { CrudService, ListParams } from "@/components/abp/crud/crud-service";
import { createCrudService } from "@/components/abp/crud/crud-service";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import {
  loadEmployeeOptions,
  useEmployeeLookupUnavailable,
  useEmployeeOptionSeed,
} from "@/components/attendance/lookups";
import { RangeHint } from "@/components/attendance/range-hint";
import { makeRequestListHook } from "@/components/attendance/request-list";
import { tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { monthStartIso, todayIso } from "@/components/attendance/time";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import {
  businessTripColumns,
  leaveColumns,
  makeupColumns,
  outingColumns,
} from "@/routes/_layout/_authed/requests/-request-columns";
import {
  pickRequestQuery,
  type RequestQueryValues,
} from "@/routes/_layout/_authed/requests/-request-query";

/** 日期区间是计算型默认值，必须在 loader 里算好，见 use-abp-table.ts 的 TSDoc：
 *  渲染期调 `new Date()` 会让服务端与客户端算出不同的今天，触发一次水合不一致。 */
function requestQueryDefaults(timeZone: string): RequestQueryValues {
  const today = todayIso(timeZone);
  return { EmployeeId: "", From: monthStartIso(today), To: today };
}

/** 起止日期必填：留空会让包装函数把 `From=`/`To=` 空串发给后端的非空 `DateOnly`，落一个 400。
 *  员工可空——四类申请端点本就支持不选人看全量。 */
function createRequestQuerySchema(L: Localize) {
  return z.object({
    EmployeeId: z.string(),
    From: z.string().min(1, L("Form:Required")),
    To: z.string().min(1, L("Form:Required")),
  });
}

/** 单员工逐日页的「申请」深链按人按天直接定位到这里（FE-D11 核对枢纽），三个键与查询表单同名。
 *  给的值覆盖 loader 的计算型默认值；键都可选，直接从侧栏进来时仍走默认区间。 */
const requestSearchSchema = z.object({
  EmployeeId: z.string().optional(),
  From: z.string().optional(),
  To: z.string().optional(),
});

export const Route = createFileRoute("/_layout/_authed/requests/")({
  beforeLoad: requirePermission(AttendancePermissions.Requests.Default),
  validateSearch: requestSearchSchema,
  // loader 默认拿不到 search，要靠 loaderDeps 把它声明成依赖，顺带让换一天的深链重新跑 loader。
  // 合并结果进的是页面那份被提升的筛选 state 的初始值，四个页签因此都用深链带来的人与区间。
  loaderDeps: ({ search }) => search,
  loader: ({ deps, context }) => {
    const defaults = requestQueryDefaults(tenantTimeZone(context.appState.config));
    return {
      EmployeeId: deps.EmployeeId ?? defaults.EmployeeId,
      From: deps.From ?? defaults.From,
      To: deps.To ?? defaults.To,
    };
  },
  component: RequestsPage,
});

/** 四类申请端点的 EmployeeId 可空：不选人也能按日期区间看全量。From/To 则必填——
 *  端点都返回不分页的 ListResultDto，共享的假分页包装（切片 + `!ready` 短路）见
 *  `components/attendance/request-list.ts` 的 `makeRequestListHook`，四个页签各调一次即可。
 *  端点 hook 包一层箭头函数转发调用，而不是把 orval 生成的重载函数直接当值传入：重载函数
 *  赋给非重载的参数类型会在个别重载分支上触发误报的类型不兼容。 */
const useLeaveRequestList = makeRequestListHook((params, options) =>
  useGetApiAttendanceLeaveRequests(params, options),
);
const useOutingRequestList = makeRequestListHook((params, options) =>
  useGetApiAttendanceOutingRequests(params, options),
);
const useBusinessTripRequestList = makeRequestListHook((params, options) =>
  useGetApiAttendanceBusinessTripRequests(params, options),
);
const useMakeupRequestList = makeRequestListHook((params, options) =>
  useGetApiAttendanceMakeupRequests(params, options),
);

const leaveService = createCrudService({
  useList: useLeaveRequestList,
  listKey: getGetApiAttendanceLeaveRequestsQueryKey,
  policy: AttendancePermissions.Requests.Default,
  supportsFilter: true,
});

const outingService = createCrudService({
  useList: useOutingRequestList,
  listKey: getGetApiAttendanceOutingRequestsQueryKey,
  policy: AttendancePermissions.Requests.Default,
  supportsFilter: true,
});

const businessTripService = createCrudService({
  useList: useBusinessTripRequestList,
  listKey: getGetApiAttendanceBusinessTripRequestsQueryKey,
  policy: AttendancePermissions.Requests.Default,
  supportsFilter: true,
});

const makeupService = createCrudService({
  useList: useMakeupRequestList,
  listKey: getGetApiAttendanceMakeupRequestsQueryKey,
  policy: AttendancePermissions.Requests.Default,
  supportsFilter: true,
});

interface RequestTabProps<TDto extends { id?: string }> {
  service: CrudService<TDto, unknown, unknown, ListParams>;
  columns: TableColumnDef<TDto>[];
  queryDefaults: RequestQueryValues;
  onSubmitted: (params: Record<string, unknown>) => void;
}

/** 四个页签同一套查询字段（员工可空、起止日期必填）与同一张表骨架，只有 service/columns 不同——
 *  四个 `useXxxRequestList` 均由 `makeRequestListHook` 生成，端点外完全相同的部分只有那一份实现。
 *  四个 `<TabsContent>` 各传一次，JSX 位置天然是独立实例，不涉及条件 hook。columns 由调用方
 *  传入模块级常量，这里不重新包一层。 */
function RequestTab<TDto extends { id?: string }>(props: RequestTabProps<TDto>) {
  const L = useLocalization();
  // 切页签后下拉要回显已选的人，否则显示「全部」而列表其实只查了一个人。
  const employeeSeed = useEmployeeOptionSeed(props.queryDefaults.EmployeeId || undefined);
  const t = useAbpTable(props.service, {
    columns: props.columns,
    query: {
      defaults: props.queryDefaults,
      validators: { onDynamic: createRequestQuerySchema(L) },
    },
  });

  // 把已提交的筛选值上报给页面，换页签时当新实例的默认值用（非活动页签会被卸载，值只能存在上层）。
  // getListParams 每次调用都返回新对象，直接进依赖数组会每渲染上报一次；跨页签沿用的只有这三个
  // 字段，所以用它们的序列化值当依赖，真正提交过新筛选时才上报。useAbpTable 的 onSubmit 不对外
  // 开放，挂不上钩子。
  const submitted = t.getListParams() as Record<string, unknown>;
  const submittedRef = useRef(submitted);
  submittedRef.current = submitted;
  const submittedKey = JSON.stringify([submitted.EmployeeId, submitted.From, submitted.To]);
  const { onSubmitted } = props;
  useEffect(() => {
    onSubmitted(submittedRef.current);
  }, [submittedKey, onSubmitted]);

  return (
    <t.Table searchPlaceholder={L("App::RequestSearchHint")}>
      <t.QueryForm>
        <t.queryForm.AppField name="EmployeeId">
          {(field) => (
            <field.ComboboxField
              label={L("App::AssignmentEmployee")}
              options={employeeSeed}
              loadOptions={loadEmployeeOptions}
              placeholder={L("App::All")}
            />
          )}
        </t.queryForm.AppField>
        <t.queryForm.AppField name="From">
          {(field) => <field.DateField label={L("App::DateFrom")} required />}
        </t.queryForm.AppField>
        <t.queryForm.AppField name="To">
          {(field) => <field.DateField label={L("App::DateTo")} required />}
        </t.queryForm.AppField>
      </t.QueryForm>
    </t.Table>
  );
}

function RequestsPage() {
  const L = useLocalization();
  const loaderDefaults = Route.useLoaderData();
  const employeeLookupUnavailable = useEmployeeLookupUnavailable();

  // 筛选值存在页面这一层：Radix 会卸载非活动的 TabsContent，存在页签里换回来就没了。
  const [queryDefaults, setQueryDefaults] = useState<RequestQueryValues>(loaderDefaults);
  // loaderDefaults 只有 loader 重跑（深链带来的 search 变了）才换身份：组件保持挂载时前进/后退
  // 到另一个深链不会重新初始化 useState，靠这个效果把新的 loader 结果同步回页面这层状态。
  useEffect(() => {
    setQueryDefaults(loaderDefaults);
  }, [loaderDefaults]);
  // 值没变就返回原对象：页签挂载时也会上报一次，照单更新会白白重渲染整页。
  const remember = useCallback((params: Record<string, unknown>) => {
    setQueryDefaults((prev) => {
      const next = pickRequestQuery(params, prev);
      return next.EmployeeId === prev.EmployeeId && next.From === prev.From && next.To === prev.To
        ? prev
        : next;
    });
  }, []);

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Requests")}</h1>

      {/* 取页面这层记着的已提交筛选值，不是页签内的表单草稿——两者在用户改了日期还没点「查询」时会不同 */}
      <RangeHint
        from={queryDefaults.From}
        to={queryDefaults.To}
        isDefault={
          queryDefaults.From === loaderDefaults.From && queryDefaults.To === loaderDefaults.To
        }
      />

      {employeeLookupUnavailable && (
        <Alert>
          <AlertDescription>{L("App::EmployeeLookupUnavailable")}</AlertDescription>
        </Alert>
      )}

      <Tabs defaultValue="leave">
        <TabsList variant="line">
          <TabsTrigger value="leave">{L("App::RequestTab:Leave")}</TabsTrigger>
          <TabsTrigger value="outing">{L("App::RequestTab:Outing")}</TabsTrigger>
          <TabsTrigger value="business-trip">{L("App::RequestTab:BusinessTrip")}</TabsTrigger>
          <TabsTrigger value="makeup">{L("App::RequestTab:Makeup")}</TabsTrigger>
        </TabsList>
        <TabsContent value="leave" className="space-y-4">
          <RequestTab
            service={leaveService}
            columns={leaveColumns}
            queryDefaults={queryDefaults}
            onSubmitted={remember}
          />
        </TabsContent>
        <TabsContent value="outing" className="space-y-4">
          <RequestTab
            service={outingService}
            columns={outingColumns}
            queryDefaults={queryDefaults}
            onSubmitted={remember}
          />
        </TabsContent>
        <TabsContent value="business-trip" className="space-y-4">
          <RequestTab
            service={businessTripService}
            columns={businessTripColumns}
            queryDefaults={queryDefaults}
            onSubmitted={remember}
          />
        </TabsContent>
        <TabsContent value="makeup" className="space-y-4">
          <RequestTab
            service={makeupService}
            columns={makeupColumns}
            queryDefaults={queryDefaults}
            onSubmitted={remember}
          />
        </TabsContent>
      </Tabs>
    </section>
  );
}
