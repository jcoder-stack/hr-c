import { parseCookieHeader, parseCultureCookie } from "@jcoder-stack/abp-react/auth";
import { AbpProxyError, CULTURE_COOKIE, callAbpWithSession } from "@jcoder-stack/abp-react/proxy";
import { createFileRoute } from "@tanstack/react-router";
import { getAuthRuntime } from "@/auth/runtime";
import {
  exportFallbackDisposition,
  exportUpstreamPath,
  parseExportSearch,
} from "@/components/attendance/export-query";
import { exportErrorPage, wantsHtml } from "@/components/attendance/export-error-page";

// 导出走 server route 而不是客户端 fetch：token 只在服务端，浏览器开不了后端链接；
// 而经这条路由的原生下载能保留后端的 `content-disposition` 文件名，二进制也不必塞进
// JSON 过 server fn 那座桥。入参解析与上游路径拼接在 `export-query.ts`。

export const Route = createFileRoute("/api/export")({
  server: {
    handlers: {
      GET: async ({ request }) => {
        const html = wantsHtml(request.headers.get("accept"));
        const cookieHeader = request.headers.get("cookie");
        const culture = parseCultureCookie(parseCookieHeader(cookieHeader)[CULTURE_COOKIE]);
        // 浏览器直接打开的导出链接出错时回一页人话；其余调用方照旧拿原始状态与正文
        const failure = (status: number, text: string, headers = new Headers()) => {
          if (!html) return new Response(text, { status, headers });
          headers.set("content-type", "text/html; charset=utf-8");
          return new Response(exportErrorPage(status, text, culture), { status, headers });
        };
        const parsed = parseExportSearch(new URL(request.url));
        if (!parsed.success) return failure(400, "invalid export request");

        const rt = getAuthRuntime();
        const headers = new Headers();
        let session = await rt.auth.session.current(cookieHeader);
        if (session !== null && rt.auth.session.isExpired(session)) {
          const fresh = await rt.auth.session.refresh(session, cookieHeader);
          session = fresh?.session ?? null;
          for (const cookie of fresh?.setCookies ?? []) headers.append("Set-Cookie", cookie);
        }
        if (session === null) return failure(401, "unauthenticated", headers);

        try {
          const res = await callAbpWithSession(rt, session, cookieHeader, {
            path: exportUpstreamPath(parsed.data),
            method: "GET",
            signal: request.signal,
          });
          for (const cookie of res.setCookies) headers.append("Set-Cookie", cookie);
          const contentType = res.headers.get("content-type");
          headers.set("content-type", contentType ?? "application/octet-stream");
          // 非 2xx 是 ABP 错误 JSON，不是文件：带上 content-disposition 会让浏览器把它当 .xlsx 下载。
          if (res.status < 300) {
            headers.set(
              "content-disposition",
              res.headers.get("content-disposition") ?? exportFallbackDisposition(parsed.data),
            );
          }
          if (res.status >= 300 && html) return failure(res.status, await new Response(res.body).text(), headers);
          // 后端非 2xx 原样透传：状态与正文都是排障依据，吞掉只会让 HR 看到一个空文件。
          return new Response(res.body, {
            status: res.status,
            headers,
          });
        } catch (error) {
          // 失败也要把过程中刷新出的会话 cookie 落到响应，否则轮换型 IdP 下用户被静默登出。
          if (error instanceof AbpProxyError)
            for (const cookie of error.setCookies) headers.append("Set-Cookie", cookie);
          return failure(502, "export failed", headers);
        }
      },
    },
  },
});
