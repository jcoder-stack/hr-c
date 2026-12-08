import { describe, expect, it } from "vitest";
import { isImpactEmpty } from "./config-impact-dialog";

describe("isImpactEmpty", () => {
  it("只有动了判定字段且有已核算日时才弹窗", () => {
    expect(isImpactEmpty({ changedFields: [], days: 0, employees: 0 })).toBe(true);
    // 动了判定字段但没有已核算日时仍然不该弹窗
    expect(isImpactEmpty({ changedFields: ["AbsenceLadder"], days: 0, employees: 0 })).toBe(true);
    expect(isImpactEmpty({ changedFields: ["AbsenceLadder"], days: 3, employees: 1 })).toBe(false);
    // 响应缺字段时按空处理
    expect(isImpactEmpty(undefined)).toBe(true);
    expect(isImpactEmpty({})).toBe(true);
  });
});
