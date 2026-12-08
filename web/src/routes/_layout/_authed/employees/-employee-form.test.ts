import { describe, expect, it } from "vitest";
import { canUnbindWecomAccount, departmentLeafText } from "./-employee-form";

describe("canUnbindWecomAccount", () => {
  it("hides the action without permission, even with a WeCom account", () => {
    expect(canUnbindWecomAccount(false, [{ provider: 0 }])).toBe(false);
  });

  it("with permission, shows the action only when a WeCom account is among the external ids", () => {
    expect(canUnbindWecomAccount(true, [])).toBe(false);
    expect(canUnbindWecomAccount(true, null)).toBe(false);
    expect(canUnbindWecomAccount(true, [{ provider: 99 }])).toBe(false);
    expect(canUnbindWecomAccount(true, [{ provider: 99 }, { provider: 0 }])).toBe(true);
  });
});

describe("departmentLeafText", () => {
  const more = (n: number) => `+${n}`;
  const path = (...segments: string[]) => ({ path: segments });

  it.each([
    ["one department shows its lowest level", [path("示例公司", "智造中心", "产品A生产部")], "产品A生产部"],
    ["several departments add the more suffix to the first one's leaf", [path("示例公司", "研发中心", "法务部"), path("示例公司", "运营中心")], "法务部+1"],
    ["a department without a path falls back to a dash", [{ path: null }], "—"],
  ])("%s", (_name, departments, text) => {
    expect(departmentLeafText(departments, undefined, more).text).toBe(text);
  });

  it("keeps every full path (below the company) in the hover title", () => {
    const result = departmentLeafText(
      [path("示例公司", "研发中心", "法务部"), path("示例公司", "运营中心")],
      undefined,
      more,
    );
    expect(result.title).toBe("研发中心/法务部\n运营中心");
  });

  it("without department rows uses the legacy department name", () => {
    expect(departmentLeafText([], "旧部门", more)).toEqual({ text: "旧部门", title: "旧部门" });
  });
});
