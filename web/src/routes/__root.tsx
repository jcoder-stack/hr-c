// 副作用：注册生成 API 客户端的 fetchFn，全应用只接线这一次。
import "@/api/abp-fetch";
import type { FrontendCatalog } from "@jcoder-stack/abp-react/i18n";
import { AppConfigProvider, SessionProvider } from "@jcoder-stack/abp-react/react";
import type { QueryClient } from "@tanstack/react-query";
import { createRootRouteWithContext, HeadContent, Outlet, Scripts } from "@tanstack/react-router";
import { lazy, type ReactNode, Suspense } from "react";
import { getAppStateFn, getIdentityFn } from "@/auth/server-fns";
import { Toaster } from "@/components/ui/sonner";
import { BRAND_TAGLINE } from "@/brand";
import { clientEnv } from "@/env";
import appCss from "@/styles.css?url";
import { RouteError, RouteNotFound } from "./shell-boundary";
import crudMessages from "@/components/abp/crud/crud-messages.json";
import layoutMessages from "@/components/abp/layout/layout-messages.json";
import adminMessages from "@/components/abp/permission/admin-messages.json";
import comboboxMessages from "@/components/combobox/combobox-messages.json";
import tableMessages from "@/components/data-table/table-messages.json";
import datePickerMessages from "@/components/date-picker/date-picker-messages.json";
import formMessages from "@/components/form/form-messages.json";
import treeMessages from "@/components/tree/tree-messages.json";
import shellMessages from "@/routes/_layout/shell-messages.json";
import appMessages from "@/i18n/app-messages.json";

/** 三层（culture → resource → key）深合并，把各块词条拼成一份 FrontendCatalog。 */
function mergeCatalogs(...catalogs: FrontendCatalog[]): FrontendCatalog {
  const merged: FrontendCatalog = {};
  for (const catalog of catalogs) {
    for (const [culture, resources] of Object.entries(catalog)) {
      merged[culture] ??= {};
      const mergedResources = merged[culture];
      for (const [resource, entries] of Object.entries(resources)) {
        mergedResources[resource] = { ...mergedResources[resource], ...entries };
      }
    }
  }
  return merged;
}

/**
 * 静态词条表，引用稳定，免得 AppConfigProvider 的 translator memo 每次渲染都重建。
 * 同名 key 后到先赢：在末尾追加你自己的词条即可覆盖块的默认文案，不必改块源码。
 */
const messages = mergeCatalogs(crudMessages, layoutMessages, adminMessages, comboboxMessages, tableMessages, datePickerMessages, formMessages, treeMessages, shellMessages, appMessages);

/** 首绘前应用主题，避免暗色闪白；与 ThemeToggle 共用 localStorage.theme 约定。 */
const THEME_SCRIPT = `(()=>{try{var t=localStorage.getItem("theme");var d=t==="dark"||((t===null||t==="system")&&matchMedia("(prefers-color-scheme: dark)").matches);document.documentElement.classList.toggle("dark",d)}catch(e){}})()`;

/** 浏览器标题的后半段。刻意不走 i18n：产品名与这句是品牌，不随界面语言改（FE-D35）。
 *  前半段取 `VITE_APP_TITLE`，那个是侧栏也在用的短名。 */

export const Route = createRootRouteWithContext<{ queryClient: QueryClient }>()({
  // 守卫读 context.identity；appState 同时喂给两个 Provider。
  // staleTime 内页内导航复用缓存，不为每次跳转付一次后端往返。鉴权态变化（登录/登出/切租户/
  // 切语言）都走整页刷新，缓存随之作废。
  beforeLoad: async ({ context }) => {
    const appState = await context.queryClient.ensureQueryData({
      queryKey: ["app-state"],
      queryFn: () => getAppStateFn(),
      staleTime: 5 * 60_000,
    });
    return { appState, identity: appState.identity };
  },
  head: () => ({
    meta: [
      { charSet: "utf-8" },
      { name: "viewport", content: "width=device-width, initial-scale=1" },
      { title: `${clientEnv.VITE_APP_TITLE} — ${BRAND_TAGLINE}` },
    ],
    links: [
      // 字体由 styles.css 自托管引入，不再挂第三方 CDN，见那里的注释。
      { rel: "stylesheet", href: appCss },
      { rel: "icon", type: "image/svg+xml", href: "/favicon.svg" },
      { rel: "manifest", href: "/manifest.webmanifest" },
      // iOS 添加到主屏幕优先用它、由系统裁圆角，所以是底色铺满的方图；manifest 里的图标在 iOS 上只作后备
      { rel: "apple-touch-icon", href: "/apple-touch-icon.png" },
    ],
  }),
  errorComponent: RouteError,
  notFoundComponent: RouteNotFound,
  component: RootComponent,
});

// 模块级稳定引用：内联箭头会让 SessionContext 的 value 每次 root 渲染都换新，
// 所有 useSession/usePermissionChecker 消费者跟着无谓重渲染。
const fetchIdentity = () => getIdentityFn();

function RootComponent() {
  const { appState } = Route.useRouteContext();
  // lang 跟随当前语言，不写死：读屏发音、断行规则与 :lang() 排版适配都靠它。
  // 切语言走整页跳转，所以 SSR 输出的就是最终值，不存在水合不一致。
  return (
    <RootDocument lang={appState.config.localization.currentCulture.name}>
      <AppConfigProvider config={appState.config} messages={messages} fallbackCulture="en">
        <SessionProvider identity={appState.identity} fetchIdentity={fetchIdentity}>
          <Outlet />
        </SessionProvider>
      </AppConfigProvider>
    </RootDocument>
  );
}

// devtools 只在开发期动态加载，不进生产包：它自带一份与本站自托管 Inter 字节相同的字体，
// 进了客户端包会被合并改名，客户端与 SSR 两次构建产出的 styles.css 哈希随之对不上，线上样式 404
const Devtools = import.meta.env.DEV ? lazy(() => import("./-devtools")) : null;

function RootDocument({ children, lang }: { children: ReactNode; lang: string }) {
  return (
    <html lang={lang} suppressHydrationWarning>
      <head>
        {/* biome-ignore lint/security/noDangerouslySetInnerHtml: 首绘前主题脚本，静态常量无注入面 */}
        <script dangerouslySetInnerHTML={{ __html: THEME_SCRIPT }} />
        <HeadContent />
      </head>
      <body>
        {children}
        <Toaster richColors position="top-center" />
        {Devtools && (
          <Suspense fallback={null}>
            <Devtools />
          </Suspense>
        )}
        <Scripts />
      </body>
    </html>
  );
}
