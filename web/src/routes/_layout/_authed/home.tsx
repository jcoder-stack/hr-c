import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { createFileRoute, useNavigate } from "@tanstack/react-router";
import { useEffect } from "react";
import { useGetApiAttendancePeriods } from "@/api/endpoints/period/period";
import { tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import { pickWorkingPeriod } from "@/routes/_layout/_authed/periods/-periods";

/**
 * 登录落点。自己不展示内容，只把人送到正在结算的那个周期的工作台。
 *
 * 原来这里是一张欢迎页：三个快捷入口是侧栏导航的复制品，唯一的状态「当前周期」还恰好是
 * HR 此刻做不了的那一期。这个系统只有一类用户、一条主线工作流，首页在中间白占一跳。
 *
 * 路由本身不挂权限守卫：它是「进入控制台」与侧栏 Home 的落点，没有任何管理权限的用户
 * 也得有地方站住，而不是砸在某个守卫的 403 上。跳不动时就留在这里说明情况。
 *
 * 「今天」在 loader 里算：渲染期调 `new Date()` 会让服务端与客户端算出不同的今天
 * （东八区凌晨尤其明显），选出来的周期就会在水合时翻转。
 */
export const Route = createFileRoute("/_layout/_authed/home")({
  loader: ({ context }) => ({ today: todayIso(tenantTimeZone(context.appState.config)) }),
  component: HomePage,
});

function HomePage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const navigate = useNavigate();
  const { today } = Route.useLoaderData();

  const canSeePeriods = can(AttendancePermissions.Periods.Default);
  const flexibleHoursOnly = !canSeePeriods && can(AttendancePermissions.FlexibleHours.Default);
  // 无周期权限的用户不发这个必然 403 的请求
  const query = useGetApiAttendancePeriods({}, { query: { enabled: canSeePeriods } });
  const target = canSeePeriods ? pickWorkingPeriod(query.data?.items ?? [], today) : undefined;
  const code = target?.code;

  useEffect(() => {
    if (flexibleHoursOnly) {
      navigate({ to: "/flexible-hours", replace: true });
      return;
    }
    if (!canSeePeriods) return;
    if (code) navigate({ to: "/periods/$code", params: { code }, replace: true });
    else if (!query.isPending) navigate({ to: "/periods", replace: true });
  }, [flexibleHoursOnly, canSeePeriods, code, query.isPending, navigate]);

  if (!canSeePeriods && !flexibleHoursOnly) {
    return (
      <section className="space-y-4">
        <h1 className="text-2xl font-normal">{L("Home:Welcome")}</h1>
        <p className="text-sm text-muted-foreground">{L("App::HomeNoAccess")}</p>
      </section>
    );
  }

  return (
    <section className="space-y-4">
      <Skeleton className="h-8 w-48" />
      <Skeleton className="h-32 w-full" />
    </section>
  );
}
