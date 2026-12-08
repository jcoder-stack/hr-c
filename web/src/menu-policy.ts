import type { MenuItem } from "@jcoder-stack/abp-react/react";
import { isGranted } from "@jcoder-stack/abp-react/permissions";

/** MenuItem.requiredPolicy 数组按「全部」判定；需要「任一」的菜单项在这里按 key 登记。 */
export function applyAnyOfPolicies<T extends MenuItem<string>>(
  items: T[],
  anyOf: Record<string, string[]>,
  grantedPolicies: Record<string, boolean>,
): T[] {
  return items.map((item) => {
    const policies = anyOf[item.key];
    const children = item.children && applyAnyOfPolicies(item.children, anyOf, grantedPolicies);
    const next = { ...item, ...(children && { children }) };
    if (policies === undefined) return next;
    // 任一授予则放行；都没有时保留整组，菜单按「全部」判定同样会剔除。
    const granted = policies.find((policy) => isGranted(grantedPolicies, policy));
    return { ...next, requiredPolicy: granted ?? policies };
  });
}
