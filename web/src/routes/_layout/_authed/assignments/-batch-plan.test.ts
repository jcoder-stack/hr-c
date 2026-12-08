import { describe, expect, it } from "vitest";
import { batchPlanCounts } from "./-batch-plan";

describe("批量分配计划", () => {
  it("省略的分组按 0 计，覆盖数按去重人数，顺延数合并顺延与拆分出的后段", () => {
    expect(batchPlanCounts({ create: [{ employeeId: "a" }] })).toEqual({
      create: 1,
      truncate: 0,
      postpone: 0,
      delete: 0,
      override: 0,
    });
    // 同一人名下两条规则分配都被覆盖：条数是 2，受影响的只有 1 人
    expect(
      batchPlanCounts({ overrideRule: [{ employeeId: "a" }, { employeeId: "a" }], overrideRuleEmployeeCount: 1 }).override,
    ).toBe(1);
    expect(
      batchPlanCounts({ postponeManual: [{ employeeId: "a" }], splitManual: [{ employeeId: "b" }, { employeeId: "c" }] })
        .postpone,
    ).toBe(3);
  });
});
