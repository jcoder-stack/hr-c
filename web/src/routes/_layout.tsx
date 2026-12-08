import { useGrantedPolicies, useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link, Outlet } from "@tanstack/react-router";
import { User } from "lucide-react";
import { useMemo } from "react";
import { AppSidebar } from "@/components/abp/layout/app-sidebar";
import { SiteHeader } from "@/components/abp/layout/site-header";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { SidebarInset, SidebarProvider } from "@/components/ui/sidebar";
import { BRAND_TAGLINE } from "@/brand";
import { clientEnv } from "@/env";
import { menuAnyOfPolicies, menuItems } from "../menu";
import { applyAnyOfPolicies } from "../menu-policy";

/** Pathless layout route: wraps every non-login page in the sidebar shell; /login sits outside it. */
export const Route = createFileRoute("/_layout")({
  component: Layout,
});

function Layout() {
  const L = useLocalization();
  const grantedPolicies = useGrantedPolicies();
  const items = useMemo(
    () => applyAnyOfPolicies(menuItems, menuAnyOfPolicies, grantedPolicies),
    [grantedPolicies],
  );
  // 引用稳定的 JSX。AppSidebar 是 memo 组件，内联元素会让它每次导航都重执行。
  const userMenuItems = useMemo(
    () => (
      <DropdownMenuItem asChild>
        <Link to="/profile">
          <User />
          {L("Admin:Profile")}
        </Link>
      </DropdownMenuItem>
    ),
    [L],
  );
  return (
    <SidebarProvider>
      <AppSidebar
        items={items}
        title={clientEnv.VITE_APP_TITLE}
        subtitle={BRAND_TAGLINE}
        userMenuItems={userMenuItems}
      />
      {/* 宽内容只在自己的容器里横向滚动，外壳必须能收缩，否则整页横向滚动、粘性首列会盖住侧栏 */}
      <SidebarInset className="min-w-0">
        <SiteHeader items={items} />
        <main className="flex flex-1 flex-col gap-4 px-6 py-5">
          <Outlet />
        </main>
      </SidebarInset>
    </SidebarProvider>
  );
}
