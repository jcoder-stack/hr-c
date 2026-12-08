import { describe, expect, it } from "vitest";
import { buildMenu } from "@jcoder-stack/abp-react/react";
import { applyAnyOfPolicies } from "./menu-policy";
import { menuAnyOfPolicies, menuItems } from "./menu";
import { AttendancePermissions } from "./permissions";

const items = [
  { key: "system", label: "System", children: [{ key: "settings", label: "Settings", to: "/settings" }] },
];
const anyOf = { settings: ["A", "B"] };

function visibleKeys(granted: Record<string, boolean>) {
  const menu = buildMenu(applyAnyOfPolicies(items, anyOf, granted), { grantedPolicies: granted });
  return menu.flatMap((item) => item.children?.map((child) => child.key) ?? []);
}

describe("applyAnyOfPolicies", () => {
  it("持有任一策略即显示菜单项，一个都没有则隐藏", () => {
    expect(visibleKeys({ B: true })).toEqual(["settings"]);
    expect(visibleKeys({ A: true, B: true })).toEqual(["settings"]);
    expect(visibleKeys({})).toEqual([]);
  });
});

describe("真实菜单", () => {
  it("只持有弹性时长权限时，顶级菜单只有首页与弹性时长", () => {
    const granted = { [AttendancePermissions.FlexibleHours.Default]: true };
    const menu = buildMenu(applyAnyOfPolicies(menuItems, menuAnyOfPolicies, granted), { grantedPolicies: granted });
    expect(menu.map((item) => item.key)).toEqual(["home", "flexible-hours"]);
  });
});
