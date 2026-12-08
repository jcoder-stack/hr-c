import { describe, expect, it } from "vitest";
import { compareDayGroups } from "./-group-comparison";

describe("compareDayGroups", () => {
  it("flags any present side pointing elsewhere or unresolved, ignores empty sides", () => {
    const agree = {
      weComRuleName: "A",
      weComRuleGroupId: "a",
      rosterGroupId: "a",
      rosterGroupName: "A",
      assignedGroupId: "a",
      assignedGroupName: "A",
      assignedSource: 4,
    };
    const cases: [string, Parameters<typeof compareDayGroups>[0], boolean][] = [
      ["all present sides agree", agree, false],
      ["wecom rule points at another group", { ...agree, weComRuleName: "B", weComRuleGroupId: "b" }, true],
      ["unknown wecom rule name", { weComRuleName: "C", weComRuleGroupId: null, assignedGroupId: "a", assignedGroupName: "A" }, true],
      ["unmatched roster group alone", { rosterGroupUnmatched: true, rosterGroupRawName: "不存在的组" }, true],
      [
        "sides with no value are ignored",
        { weComRuleName: null, rosterGroupId: null, rosterGroupUnmatched: false, assignedGroupId: "a", assignedGroupName: "A" },
        false,
      ],
    ];
    for (const [label, day, mismatch] of cases) expect(compareDayGroups(day).mismatch, label).toBe(mismatch);
  });
});
