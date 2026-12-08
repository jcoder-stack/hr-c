import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Outlet } from "@tanstack/react-router";
import { requireAuth } from "@/auth";
import { EmployeePeriodPopupProvider } from "@/routes/_layout/_authed/periods/-employee-period-popup";

/**
 * Pathless layout route: guards every child route behind an authenticated session.
 * loginPath 必须显式给：默认值是 OIDC 入口，而本应用只开密码策略，走那条路会到达
 * 一个没有注册回调地址的授权端点并报 invalid_request。
 */
export const Route = createFileRoute("/_layout/_authed")({
  beforeLoad: requireAuth({ loginPath: "/login" }),
  pendingComponent: AuthPending,
  component: () => (
    <EmployeePeriodPopupProvider>
      <Outlet />
    </EmployeePeriodPopupProvider>
  ),
});

function AuthPending() {
  const L = useLocalization();
  return <p>{L("Shell:Loading")}</p>;
}
