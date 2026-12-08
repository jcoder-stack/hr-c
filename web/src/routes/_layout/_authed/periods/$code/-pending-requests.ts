import { useGetApiAttendanceBusinessTripRequests } from "@/api/endpoints/business-trip-request/business-trip-request";
import { useGetApiAttendanceLeaveRequests } from "@/api/endpoints/leave-request/leave-request";
import { useGetApiAttendanceMakeupRequests } from "@/api/endpoints/makeup-request/makeup-request";
import { useGetApiAttendanceOutingRequests } from "@/api/endpoints/outing-request/outing-request";
import { JcStackAttendanceRequestImportedRequestStatus as ImportedRequestStatus } from "@/api/models";
import { toDateInput } from "@/components/attendance/time";

/** 只算企微里还在审批中的单：它们通过并重新导入前不参与核算。驳回的不算——员工常常驳回后重提一张并通过，算进来会让 HR 以为还缺单。 */
export const PENDING = ImportedRequestStatus.NUMBER_2;

/** 卡片要按人去重，只能把单拉回来数；ABP 分页的上限就是一次能取的最多条数。 */
export const PENDING_FETCH_LIMIT = 1000;

export const PENDING_KINDS = ["leave", "outing", "business-trip", "makeup"] as const;
export type PendingKind = (typeof PENDING_KINDS)[number];

export const PENDING_KIND_LABELS: Record<PendingKind, string> = {
  leave: "App::RequestTab:Leave",
  outing: "App::RequestTab:Outing",
  "business-trip": "App::RequestTab:BusinessTrip",
  makeup: "App::RequestTab:Makeup",
};

export interface PendingList {
  items?: { employeeId?: string }[] | null;
  totalCount?: number;
}

/**
 * 四类审批中的单合起来涉及几个人。某一类的单超过一次能取的条数时数不全，
 * `complete` 为 false，卡片显示为「至少」。
 */
export function countPendingEmployees(lists: PendingList[]): { count: number; complete: boolean } {
  const employees = new Set<string>();
  let complete = true;
  for (const list of lists) {
    const items = list.items ?? [];
    if ((list.totalCount ?? 0) > items.length) complete = false;
    for (const item of items) if (item.employeeId) employees.add(item.employeeId);
  }
  return { count: employees.size, complete };
}

/** 有审批中单的第一类，都没有时落在请假；进详情页默认停在有内容的 tab 上。 */
export function firstPendingKind(totals: Partial<Record<PendingKind, number>>): PendingKind {
  return PENDING_KINDS.find((kind) => (totals[kind] ?? 0) > 0) ?? "leave";
}

/** 周期内审批中的四类单，卡片与详情页 tab 角标共用这一组查询，进详情页时直接走缓存。 */
export function usePendingRequests(dateFrom: string | undefined, dateTo: string | undefined) {
  const from = toDateInput(dateFrom);
  const to = toDateInput(dateTo);
  const params = { From: from, To: to, Status: PENDING, MaxResultCount: PENDING_FETCH_LIMIT };
  const options = { query: { enabled: from !== "" && to !== "" } };
  const leave = useGetApiAttendanceLeaveRequests(params, options);
  const outing = useGetApiAttendanceOutingRequests(params, options);
  const trip = useGetApiAttendanceBusinessTripRequests(params, options);
  const makeup = useGetApiAttendanceMakeupRequests(params, options);
  const queries = [leave, outing, trip, makeup];
  if (queries.some((q) => !q.data)) {
    return { ready: false as const, isError: queries.some((q) => q.isError) };
  }
  return {
    ready: true as const,
    isError: false,
    totals: {
      leave: leave.data?.totalCount ?? 0,
      outing: outing.data?.totalCount ?? 0,
      "business-trip": trip.data?.totalCount ?? 0,
      makeup: makeup.data?.totalCount ?? 0,
    } satisfies Record<PendingKind, number>,
    employees: countPendingEmployees(queries.map((q) => q.data ?? {})),
  };
}
