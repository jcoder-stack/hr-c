import type { MenuItem } from "@jcoder-stack/abp-react/react";
import { type ComponentProps, memo, type ReactNode } from "react";
import { BrandMark } from "@/components/abp/layout/brand-mark";
import { NavMain } from "@/components/abp/layout/nav-main";
import { NavSearch } from "@/components/abp/layout/nav-search";
import { NavUser } from "@/components/abp/layout/nav-user";
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
} from "@/components/ui/sidebar";

/** memo：布局壳每次导航都重渲染，侧栏 props 引用稳定时整棵子树跳过重执行。激活态高亮由 NavMain 内部订阅 pathname 自行更新，不依赖父级渲染。 */
export const AppSidebar = memo(function AppSidebar({
  items,
  title,
  subtitle,
  logo,
  userMenuItems,
  ...props
}: {
  items: MenuItem[];
  title: string;
  /** 标题下的第二行；不给则只渲染标题那一行。 */
  subtitle?: string;
  logo?: ReactNode;
  userMenuItems?: ReactNode;
} & ComponentProps<typeof Sidebar>) {
  return (
    <Sidebar variant="inset" collapsible="icon" {...props}>
      <SidebarHeader>
        <SidebarMenu>
          <SidebarMenuItem>
            {/* 副标题在 168px 的文字栏里放不下一行（整句要 213px），让它折行而不是省略号——
                省略号把一句品牌语切成半句，比多占一行难看。高度因此改为按内容撑开。 */}
            <SidebarMenuButton size="lg" className="h-auto min-h-12" asChild>
              <a href="/">
                {/* size-8! 提权：SidebarMenuButton 带 [&>svg]:size-4，会把标识压成 16px */}
                {logo ?? <BrandMark className="size-8! shrink-0" />}
                <span className="flex min-w-0 flex-col justify-center">
                  <span className="truncate font-medium leading-tight">{title}</span>
                  {/* 品牌语走 11px：13px 下整句要 182px、放不进 168px 的文字栏，折行又会把
                      两行的品牌块撑成三行。这里不是靠小一号字造层次（那是 DESIGN.md 反对的），
                      是这一行必须完整、且只能占一行 */}
                  {subtitle !== undefined && (
                    <span className="truncate text-2xs text-muted-foreground leading-tight">
                      {subtitle}
                    </span>
                  )}
                </span>
              </a>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
        <NavSearch items={items} />
      </SidebarHeader>
      <SidebarContent>
        <NavMain items={items} />
      </SidebarContent>
      <SidebarFooter>
        <NavUser userMenuItems={userMenuItems} />
      </SidebarFooter>
    </Sidebar>
  );
});
