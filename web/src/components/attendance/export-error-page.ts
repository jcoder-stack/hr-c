import appMessages from "@/i18n/app-messages.json";

/**
 * 导出是浏览器直接打开的原生链接：出错时整页显示 ABP 的错误 JSON 或英文纯文本，HR 看不懂，还离开了系统页面。
 * 浏览器打开时回一页人话；接口调用方（MCP、脚本，不收 text/html）照旧拿原始状态与正文作排障依据。
 */
export function wantsHtml(accept: string | null): boolean {
  return (accept ?? "").includes("text/html");
}

/** 词库里有复数形式的对象值，这里只取字符串词条。 */
type Messages = Record<string, unknown>;

/** 跟界面同一个来源：界面语言来自 ABP 的文化 cookie，没切换过就是后端默认的简体中文；不看浏览器的 Accept-Language。 */
function languageOf(culture: string | null): "en" | "zh-Hans" {
  return (culture ?? "").trim().toLowerCase().startsWith("en") ? "en" : "zh-Hans";
}

/** ABP 错误响应 `{ error: { message, details } }` 里给人看的部分；读不出时为空，由调用方按状态码兜底。 */
export function abpErrorText(body: string): string | null {
  try {
    const error = (JSON.parse(body) as { error?: { message?: unknown; details?: unknown } }).error;
    const parts = [error?.message, error?.details].filter(
      (p): p is string => typeof p === "string" && p.trim().length > 0,
    );
    return parts.length > 0 ? parts.join("\n") : null;
  } catch {
    return null;
  }
}

/** 登录过期与没权限是 HR 能自己处理的两种，单独说；其余一律「请稍后重试或联系管理员」。 */
export function exportErrorFallbackKey(status: number): string {
  if (status === 401) return "ExportError:Unauthenticated";
  if (status === 403) return "ExportError:Forbidden";
  return "ExportError:Generic";
}

function escapeHtml(text: string): string {
  return text.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]!);
}

export function exportErrorPage(status: number, body: string, culture: string | null): string {
  const lang = languageOf(culture);
  const all = (appMessages as unknown as Record<string, { App: Messages }>)[lang]!.App;
  const m = (key: string) => (typeof all[key] === "string" ? (all[key] as string) : "");
  const detail = abpErrorText(body) ?? m(exportErrorFallbackKey(status));
  // 独立页面拿不到应用的主题令牌，用系统色 Canvas / CanvasText 跟随明暗模式
  return `<!doctype html>
<html lang="${lang}">
<head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>${escapeHtml(m("ExportError:Title"))}</title>
<style>:root{color-scheme:light dark}body{font-family:system-ui,sans-serif;background:Canvas;color:CanvasText;margin:0;padding:48px 16px}main{max-width:560px;margin:0 auto}h1{font-size:20px;font-weight:400}p{white-space:pre-wrap;line-height:1.6}a{color:LinkText}</style>
</head>
<body><main>
<h1>${escapeHtml(m("ExportError:Title"))}</h1>
<p>${escapeHtml(detail)}</p>
<p><a href="javascript:history.back()">${escapeHtml(m("ExportError:Back"))}</a></p>
</main></body></html>`;
}
