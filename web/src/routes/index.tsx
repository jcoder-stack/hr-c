import { createFileRoute, redirect } from "@tanstack/react-router";

/** 本应用只开密码登录（FE-D5），脚手架的营销首页与它的授权码 Sign in 入口对 HR 是死路；
 *  根路径直接进应用，未登录由 _authed 的 requireAuth 送去 /login。 */
export const Route = createFileRoute("/")({
  beforeLoad: () => {
    throw redirect({ to: "/home" });
  },
});
