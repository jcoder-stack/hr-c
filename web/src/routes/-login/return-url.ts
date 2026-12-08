// 只接受站内相对路径，避免登录成功后被跳到外站
export function resolveReturnUrl(raw: string | undefined): string {
  if (raw !== undefined && raw.startsWith("/") && !raw.startsWith("//")) return raw;
  return "/";
}
