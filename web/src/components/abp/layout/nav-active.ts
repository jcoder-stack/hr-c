/**
 * 侧栏当前项的匹配。
 *
 * 菜单项指向列表页（`/periods`），而用户大部分时间停在它的详情页（`/periods/2026-08`、
 * `/periods/2026-08/issues`）。用字符串相等判断的话，这些页面上侧栏不会有任何项被点亮，
 * 「我在哪」这条信号在整片详情页上是哑的。
 *
 * 判据是「在段边界上的前缀」：`/periods` 命中 `/periods/2026-08`，但不命中 `/periods-x`。
 * 命中多个时取最长的那个——`/identity` 与 `/identity/users` 同时存在时只应亮后者。
 */
export function activeMenuPath(
  candidates: readonly (string | undefined)[],
  pathname: string,
): string | undefined {
  const path = pathname.length > 1 && pathname.endsWith("/") ? pathname.slice(0, -1) : pathname;
  let best: string | undefined;
  for (const to of candidates) {
    if (to === undefined) continue;
    if (path !== to && !path.startsWith(`${to}/`)) continue;
    if (best === undefined || to.length > best.length) best = to;
  }
  return best;
}
