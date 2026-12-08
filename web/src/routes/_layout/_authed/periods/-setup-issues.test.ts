import { describe, expect, it } from "vitest";
import { sameConflictCount } from "./-setup-issues";

describe("sameConflictCount", () => {
  it("counts other employees whose conflicting rule set matches exactly", () => {
    const rules = [{ ruleId: "r1" }, { ruleId: "r2" }];
    const a = { type: 7, employeeId: "e1", conflictingRules: rules } as never;
    const reordered = { type: 7, employeeId: "e2", conflictingRules: [{ ruleId: "r2" }, { ruleId: "r1" }] } as never;
    const other = { type: 7, employeeId: "e3", conflictingRules: [{ ruleId: "r1" }, { ruleId: "r3" }] } as never;
    const subset = { type: 7, employeeId: "e4", conflictingRules: [{ ruleId: "r1" }] } as never;
    expect(sameConflictCount([a, reordered, other, subset], a)).toBe(1);
    expect(sameConflictCount([a, reordered, other, subset], other)).toBe(0);

    // 同一员工的多行只算一人
    const a2 = { type: 7, employeeId: "e1", gapFrom: "2026-08-20", conflictingRules: rules } as never;
    const b2 = { type: 7, employeeId: "e2", gapFrom: "2026-08-20", conflictingRules: rules } as never;
    expect(sameConflictCount([a, a2, reordered, b2], a)).toBe(1);

    // 没有冲突规则或没有员工的行不抛错
    expect(sameConflictCount([{ type: 0, employeeId: "e1" }, { type: 0, employeeId: "e2" }] as never, { type: 0, employeeId: "e1" } as never)).toBe(0);
    const unbound = { type: 11, employeeId: null, conflictingRules: [{ ruleId: "r1" }] } as never;
    expect(sameConflictCount([unbound, subset], unbound)).toBe(0);
  });
});
