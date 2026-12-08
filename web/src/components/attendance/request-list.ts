import type { keepPreviousData } from "@tanstack/react-query";
import type { ListParams } from "@/components/abp/crud/crud-service";

interface AttendanceListQueryResult<TDto> {
  data?: { items?: TDto[] | null; totalCount?: number } | null;
  isPending: boolean;
  isFetching: boolean;
  isError: boolean;
}

interface AttendanceListHookOptions {
  query?: { placeholderData?: typeof keepPreviousData };
}

/** 四类假勤申请端点共用的查询参数形状；各自的生成参数类型都是它的超集
 *  （多一个可选 Status 或更窄的必填性），结构兼容即可，不必逐个端点重复声明。
 *  四张表都没有可排序列，端点也就没开 `Sorting`。 */
interface AttendanceQueryParams {
  Filter?: string;
  EmployeeId?: string;
  From?: string;
  To?: string;
  SkipCount?: number;
  MaxResultCount?: number;
}

/** 表格工具条的关键字。`Filter` 由 toAbpListParams 产出，已 trim 且空值不写键，这里的空串折叠只是防御。 */
function toFilter(params: ListParams): string | undefined {
  const filter = params.Filter ? String(params.Filter) : "";
  return filter === "" ? undefined : filter;
}

/** 四类申请的就绪条件：EmployeeId 可空，端点本就支持不选人看全量；From/To 必填。 */
function toRequestQuery(params: ListParams): { query: AttendanceQueryParams; ready: boolean } {
  const employeeId = params.EmployeeId ? String(params.EmployeeId) : undefined;
  const from = String(params.From ?? "");
  const to = String(params.To ?? "");
  return {
    query: {
      Filter: toFilter(params),
      EmployeeId: employeeId,
      From: from,
      To: to,
      SkipCount: params.SkipCount,
      MaxResultCount: params.MaxResultCount,
    },
    ready: from !== "" && to !== "",
  };
}

/**
 * 四类假勤申请共用的列表包装：端点服务端分页，这里只透传分页参数并把总数原样交给
 * `useAbpTable`。`!ready` 时直接短路成空结果，不把 query.data 交给下游——
 * `placeholderData: keepPreviousData` 不受 enabled:false 抑制，禁用态的 query.data
 * 仍会被上一次的占位数据填回，`isPending` 也会一直停在 true。
 */
export function makeRequestListHook<TDto extends { id?: string }>(
  useEndpoint: (
    params: AttendanceQueryParams,
    options: { query: { enabled: boolean; placeholderData?: typeof keepPreviousData } },
  ) => AttendanceListQueryResult<TDto>,
  toQuery: (params: ListParams) => { query: AttendanceQueryParams; ready: boolean } = toRequestQuery,
) {
  return function useAttendanceRequestList(params: ListParams, options?: AttendanceListHookOptions) {
    const { query: queryParams, ready } = toQuery(params);
    const query = useEndpoint(queryParams, {
      query: { enabled: ready, placeholderData: options?.query?.placeholderData },
    });
    if (!ready) {
      return { ...query, isPending: false, data: { items: [], totalCount: 0 } };
    }
    return {
      ...query,
      data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
    };
  };
}
