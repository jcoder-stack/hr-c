/**
 * 去掉响应里所有 Set-Cookie 的 Secure 属性。
 * 语言与租户切换的 cookie 由 abp-react 写死带 Secure、没有开关；http 部署时浏览器会静默丢弃它们，切换就不生效。
 */
export function withoutSecureCookies(response: Response): Response {
  const headers = new Headers(response.headers);
  const cookies = headers.getSetCookie();
  headers.delete("Set-Cookie");
  for (const cookie of cookies) {
    headers.append("Set-Cookie", cookie.replace(/;\s*Secure(?=;|$)/gi, ""));
  }
  return new Response(response.body, { status: response.status, statusText: response.statusText, headers });
}
