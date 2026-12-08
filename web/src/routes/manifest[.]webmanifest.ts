import { createFileRoute } from "@tanstack/react-router";
import { BRAND_TAGLINE } from "@/brand";
import { clientEnv } from "@/env";

/**
 * 安装为桌面应用用的 Web App Manifest。不放 public/：名称要跟 `VITE_APP_TITLE` 同源，
 * 而且静态伺服（srvx）不认 `.webmanifest`，会回 `application/octet-stream`。
 * 浏览器取 manifest 与图标都不带 cookie，所以这条路由不能要求登录。
 */
const manifest = {
  id: "/",
  name: `${clientEnv.VITE_APP_TITLE} — ${BRAND_TAGLINE}`,
  short_name: clientEnv.VITE_APP_TITLE,
  start_url: "/",
  // 不写 scope 时按添加时所在页面推算，深层页面装出来的应用会把 /login、/api/auth/* 当成站外
  scope: "/",
  display: "standalone",
  // 独立窗口标题栏用 favicon 那块藏蓝；启动画面底色取浅色主题的页面底色
  theme_color: "#001E4F",
  background_color: "#F6F9FD",
  icons: [
    { src: "/icon-192.png", sizes: "192x192", type: "image/png" },
    { src: "/icon-512.png", sizes: "512x512", type: "image/png" },
    { src: "/icon-maskable-512.png", sizes: "512x512", type: "image/png", purpose: "maskable" },
  ],
};

export const Route = createFileRoute("/manifest.webmanifest")({
  server: {
    handlers: {
      GET: () =>
        new Response(JSON.stringify(manifest), {
          headers: { "Content-Type": "application/manifest+json; charset=utf-8" },
        }),
    },
  },
});
