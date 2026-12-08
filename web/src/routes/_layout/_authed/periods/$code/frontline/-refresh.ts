import type { QueryClient } from "@tanstack/react-query";
import { getGetApiAttendancePeriodsCodeFrontlineReconcileQueryKey } from "@/api/endpoints/frontline-reconcile/frontline-reconcile";
import {
  getGetApiAttendancePeriodsCodeFrontlineWorkbenchCountsQueryKey,
  getGetApiAttendancePeriodsCodeFrontlineWorkbenchQueryKey,
} from "@/api/endpoints/frontline-workbench/frontline-workbench";
import { getGetApiAttendancePeriodsCodeOvertimeReviewsQueryKey } from "@/api/endpoints/overtime-review/overtime-review";

/** 加班核对的决定会消掉一线对账的加班差异，工作台的人数也跟着变：几份缓存一起作废（按前缀，不分参数）。 */
export function refreshFrontline(queryClient: QueryClient, code: string) {
  return Promise.all(
    [
      getGetApiAttendancePeriodsCodeOvertimeReviewsQueryKey(code),
      getGetApiAttendancePeriodsCodeFrontlineReconcileQueryKey(code),
      getGetApiAttendancePeriodsCodeFrontlineWorkbenchQueryKey(code),
      getGetApiAttendancePeriodsCodeFrontlineWorkbenchCountsQueryKey(code),
    ].map((queryKey) => queryClient.invalidateQueries({ queryKey })),
  );
}
