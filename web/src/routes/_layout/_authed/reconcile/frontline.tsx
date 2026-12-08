import { createFileRoute, Navigate, redirect } from "@tanstack/react-router";
import { z } from "zod";
import { useGetApiAttendancePeriods } from "@/api/endpoints/period/period";
import { requirePermission } from "@/auth";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import { sortPeriodsByDateFromDesc } from "@/routes/_layout/_authed/periods/-periods";

/** 一线人员对账并进了一线工作台：带周期的直接跳过去，没带的（侧栏入口）取最近一个汇总过的周期。 */
export const Route = createFileRoute("/_layout/_authed/reconcile/frontline")({
  validateSearch: z.object({ period: z.string().optional() }),
  beforeLoad: (ctx) => {
    requirePermission(AttendancePermissions.Periods.Default)(ctx);
    const { period } = ctx.search;
    if (period) throw redirect({ to: "/periods/$code/frontline", params: { code: period }, search: { tab: "summary" }, replace: true });
  },
  component: LatestPeriodRedirect,
});

function LatestPeriodRedirect() {
  const query = useGetApiAttendancePeriods({});
  if (query.isPending) return <Skeleton className="h-40 w-full" />;
  const latest = sortPeriodsByDateFromDesc(query.data?.items ?? []).find((p) => p.code && p.summarizedAtUtc);
  return latest?.code ? (
    <Navigate to="/periods/$code/frontline" params={{ code: latest.code }} replace />
  ) : (
    <Navigate to="/periods" replace />
  );
}
