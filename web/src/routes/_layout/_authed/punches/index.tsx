import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { z } from "zod";
import {
  getGetApiAttendancePunchesQueryKey,
  useGetApiAttendancePunches,
} from "@/api/endpoints/punch-record/punch-record";
import type { JcStackAttendancePunchPunchRecordDto } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { EmployeeCell } from "@/components/attendance/entity-cells";
import {
  loadEmployeeOptions,
  useEmployeeLookupUnavailable,
  useEmployeeOptionSeed,
} from "@/components/attendance/lookups";
import { punchSourceKey } from "@/components/attendance/punch-source";
import { RangeHint } from "@/components/attendance/range-hint";
import { Instant, tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { monthStartIso, todayIso } from "@/components/attendance/time";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { AttendancePermissions } from "@/permissions";

interface PunchQueryDefaults {
  EmployeeId: string;
  From: string;
  To: string;
}

/** 日期区间是计算型默认值（"本月一号到今天"），必须在 loader 里算好：渲染期调 `new Date()`
 *  会让服务端与客户端算出不同的今天（东八区凌晨尤其明显），触发一次水合不一致。 */
function punchQueryDefaults(timeZone: string): PunchQueryDefaults {
  const today = todayIso(timeZone);
  return { EmployeeId: "", From: monthStartIso(today), To: today };
}

/** 单员工逐日页的「打卡」深链按人按天直接定位到这里（FE-D11 核对枢纽），三个键与查询表单同名。
 *  给的值覆盖 loader 的计算型默认值；键都可选，直接从侧栏进来时仍走默认区间。 */
const punchSearchSchema = z.object({
  EmployeeId: z.string().optional(),
  From: z.string().optional(),
  To: z.string().optional(),
});

/** 起止日期必填：留空会让包装函数把 `From=`/`To=` 空串发给后端的非空 `DateOnly`，落一个 400。 */
function createPunchQuerySchema(L: Localize) {
  return z.object({
    EmployeeId: z.string(),
    From: z.string().min(1, L("Form:Required")),
    To: z.string().min(1, L("Form:Required")),
  });
}

export const Route = createFileRoute("/_layout/_authed/punches/")({
  beforeLoad: requirePermission(AttendancePermissions.Punches.Default),
  validateSearch: punchSearchSchema,
  // loader 默认拿不到 search，要靠 loaderDeps 把它声明成依赖，顺带让换一天的深链重新跑 loader。
  loaderDeps: ({ search }) => search,
  loader: ({ deps, context }) => {
    const defaults = punchQueryDefaults(tenantTimeZone(context.appState.config));
    return {
      EmployeeId: deps.EmployeeId ?? defaults.EmployeeId,
      From: deps.From ?? defaults.From,
      To: deps.To ?? defaults.To,
    };
  },
  component: PunchesRoute,
});

/** `useAbpTable` 的查询状态只在挂载时用 `query.defaults` 播种一次，之后不会跟着新的
 *  loader 结果重新播种；组件保持挂载时前进/后退到另一个深链，筛选状态就会卡在旧值。
 *  用按 search 派生的 `key` 逼组件在深链变化时重新挂载，而不是改 useAbpTable 内部状态。 */
function PunchesRoute() {
  const search = Route.useSearch();
  return <PunchesPage key={JSON.stringify(search)} />;
}

/** 照 src/api/models/jcStackAttendancePunchPunchKind.ts 的实际成员抄。 */
const PUNCH_KIND_KEYS: Record<number, string> = {
  0: "App::PunchKind:Normal",
  1: "App::PunchKind:Outing",
};

/** 起止日期是端点的非空 `DateOnly`：空串会落一个 400，查询表单已把两者标成必填，这里再兜一层。
 *  其余条件都是可选筛选项，端点自己分页，页码与总数直接由它给。 */
function usePunchList(
  params: ListParams,
  options?: { query?: { placeholderData?: typeof keepPreviousData } },
) {
  const from = String(params.From ?? "");
  const to = String(params.To ?? "");
  const enabled = from !== "" && to !== "";
  const query = useGetApiAttendancePunches(
    {
      Filter: params.Filter ? String(params.Filter) : undefined,
      EmployeeId: params.EmployeeId ? String(params.EmployeeId) : undefined,
      From: from,
      To: to,
      Sorting: params.Sorting,
      SkipCount: params.SkipCount,
      MaxResultCount: params.MaxResultCount,
    },
    {
      query: {
        enabled,
        placeholderData: options?.query?.placeholderData,
      },
    },
  );
  // 禁用态要自己交出空结果：`isPending` 会一直停在 true（表格永远转圈），而
  // `placeholderData: keepPreviousData` 不受 enabled:false 抑制，query.data 仍会被占位数据填回。
  if (!enabled) return { ...query, isPending: false, data: { items: [], totalCount: 0 } };
  return {
    ...query,
    data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
  };
}

const punchService = createCrudService({
  useList: usePunchList,
  listKey: getGetApiAttendancePunchesQueryKey,
  policy: AttendancePermissions.Punches.Default,
  supportsFilter: true,
});

/** 企微记录号只读展示，宽度紧张时截断，靠 title 补全文（同员工页的外部字段处方）。 */
function ExternalIdCell(props: { value: string | null | undefined }) {
  const text = props.value ?? "";
  return (
    <span className="block max-w-40 truncate" title={text || undefined}>
      {text}
    </span>
  );
}

const col = createAbpColumns<JcStackAttendancePunchPunchRecordDto>();
const columns = [
  col.display({
    id: "employeeName",
    header: columnHeader("App::AssignmentEmployee"),
    cell: ({ row }) => <EmployeeCell name={row.original.employeeName} id={row.original.employeeId} />,
    // 姓名不在打卡表上，端点的排序白名单里没有它
    enableSorting: false,
  }),
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  // accessor 而非 display：display 列没有 accessorFn，TanStack 一律判成不可排序
  col.text("punchTimeUtc", "App::PunchTime", {
    cell: ({ row }) => <Instant value={row.original.punchTimeUtc} />,
  }),
  col.enum("kind", "App::PunchKind", { map: PUNCH_KIND_KEYS, enableSorting: false }),
  col.display({
    id: "source",
    header: columnHeader("App::PunchSource"),
    cell: ({ row }) => <PunchSourceCell punch={row.original} />,
    enableSorting: false,
  }),
  col.display({
    id: "externalRecordId",
    header: columnHeader("App::PunchExternalId"),
    cell: ({ row }) => <ExternalIdCell value={row.original.externalRecordId} />,
    enableSorting: false,
  }),
  col.text("remark", "App::PunchRemark", { enableSorting: false }),
];

function PunchSourceCell(props: { punch: JcStackAttendancePunchPunchRecordDto }) {
  const L = useLocalization();
  const key = punchSourceKey(props.punch);
  return key ? L(key) : null;
}

function PunchesPage() {
  const L = useLocalization();
  const queryDefaults = Route.useLoaderData();
  const employeeLookupUnavailable = useEmployeeLookupUnavailable();
  // 从逐日页深链带着 EmployeeId 进来时，下拉要显示这个人而不是一串 id
  const employeeSeed = useEmployeeOptionSeed(queryDefaults.EmployeeId || undefined);

  const t = useAbpTable(punchService, {
    columns,
    query: { defaults: queryDefaults, validators: { onDynamic: createPunchQuerySchema(L) } },
  });

  // 查询范围看的是已提交的查询参数，不是查询表单的草稿值：用户正在输入还没提交时，
  // 表格显示的仍是上一次提交的结果。getListParams 的声明类型只列 ABP 分页协议字段。
  const submittedParams = t.getListParams() as Record<string, unknown>;

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Punches")}</h1>

      <RangeHint
        from={submittedParams.From}
        to={submittedParams.To}
        isDefault={
          submittedParams.From === queryDefaults.From && submittedParams.To === queryDefaults.To
        }
      />

      {employeeLookupUnavailable && (
        <Alert>
          <AlertDescription>{L("App::EmployeeLookupUnavailable")}</AlertDescription>
        </Alert>
      )}

      <t.Table>
        <t.QueryForm>
          <t.queryForm.AppField name="EmployeeId">
            {(field) => (
              <field.ComboboxField
                label={L("App::AssignmentEmployee")}
                options={employeeSeed}
                loadOptions={loadEmployeeOptions}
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
    </section>
  );
}
