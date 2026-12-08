import { describe, expect, it } from "vitest";
import type { ExpansionPlan, RuleConflict } from "./expansion-plan";
import {
  canResolveByPriority,
  highestPriorityLoser,
  isPlanEmpty,
  needsConflictAcknowledgement,
  planCounts,
} from "./expansion-plan";

function conflict(...priorities: number[]): RuleConflict {
  return {
    employeeId: "e1",
    rules: priorities.map((priority, index) => ({ ruleId: `r${index}`, priority })),
  };
}

describe("isPlanEmpty", () => {
  it("没有逐人变化且没有冲突才是空计划，没有计划也当作空", () => {
    expect(isPlanEmpty({ created: 0, updated: 0, closed: 0, changes: [] })).toBe(true);
    // 后端三计数为零但有 Delete 这类不计数的变化
    expect(isPlanEmpty({ created: 0, updated: 0, closed: 0, changes: [{ employeeId: "a", kind: 3 }] })).toBe(false);
    expect(isPlanEmpty(undefined)).toBe(true);
    // 整条规则的人全撞上冲突：判成空计划的话「这些人不会进本规则」一个字都不会出现
    const plan: ExpansionPlan = { changes: [], conflicts: [conflict(0, 0)] };
    expect(isPlanEmpty(plan)).toBe(false);
    expect(needsConflictAcknowledgement(plan)).toBe(true);
  });
});

describe("planCounts", () => {
  it("按变化类型自己数，不读后端的三计数；没有明细时都是 0", () => {
    expect(
      planCounts({
        created: 99,
        updated: 99,
        closed: 99,
        changes: [
          { employeeId: "a", kind: 0 },
          { employeeId: "b", kind: 0 },
          { employeeId: "c", kind: 1 },
          { employeeId: "d", kind: 2 },
          { employeeId: "e", kind: 3 },
        ],
      }),
    ).toEqual({ created: 2, updated: 1, closed: 1, revoked: 1 });
    expect(planCounts(undefined)).toEqual({ created: 0, updated: 0, closed: 0, revoked: 0 });
  });
});

describe("canResolveByPriority", () => {
  it("同档才给「让某条优先」，已分高低或只有一条规则时不给", () => {
    expect(canResolveByPriority(conflict(0, 0))).toBe(true);
    expect(canResolveByPriority(conflict(1, 0))).toBe(false);
    expect(canResolveByPriority(conflict(0))).toBe(false);
  });
});

describe("highestPriorityLoser", () => {
  it("在胜出者以外取优先级最高的一条，同为最高取靠前的，只剩胜出者时没有", () => {
    const rules = [
      { ruleId: "a", priority: 1 },
      { ruleId: "b", priority: 5 },
      { ruleId: "c", priority: 3 },
    ];
    expect(highestPriorityLoser(rules, "a")?.ruleId).toBe("b");
    expect(highestPriorityLoser(rules, "b")?.ruleId).toBe("c");
    const tied = [
      { ruleId: "a", priority: 2 },
      { ruleId: "b", priority: 2 },
      { ruleId: "c", priority: 2 },
    ];
    expect(highestPriorityLoser(tied, "a")?.ruleId).toBe("b");
    expect(highestPriorityLoser(tied, "b")?.ruleId).toBe("a");
    expect(highestPriorityLoser([{ ruleId: "a", priority: 1 }], "a")).toBeUndefined();
  });
});
