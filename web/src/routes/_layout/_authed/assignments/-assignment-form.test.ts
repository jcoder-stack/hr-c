import { describe, expect, it } from "vitest";
import {
  ASSIGNMENT_SOURCE,
  createAssignmentSchema,
  createBatchSchema,
  findOverriddenRuleAssignments,
  isRuleGenerated,
  isSystemManaged,
  periodsOverlap,
  resolveUpdateAnchorVisible,
} from "./-assignment-form";
import { WORK_PATTERN_TYPE } from "@/routes/_layout/_authed/attendance-groups/-group-form";

const L = ((key: string) => key) as never;
const base = {
  employeeId: "e1",
  attendanceGroupId: "g1",
  effectiveDate: "2026-09-01",
  expiryDate: "",
  anchorDate: "",
};
/** 测试里 g1 是大小周组、g2 是循环组、g3 是周排组，与后端 WorkPatternType 的整型编号一致。 */
const resolve = (id: string): number | undefined => ({ g1: 1, g2: 2, g3: 0 })[id];

const batchBase = {
  employeeIds: ["e1"],
  attendanceGroupId: "g1",
  effectiveDate: "2026-09-01",
  expiryDate: "",
  anchorDate: "",
  closeExistingManual: true,
};

describe("createAssignmentSchema / createBatchSchema", () => {
  it("rejects an expiry before the effective date, treats empty expiry as open-ended", () => {
    const create = createAssignmentSchema(L, "create", resolve);
    const early = create.safeParse({ ...base, expiryDate: "2026-08-31" });
    expect(early.error?.issues.some((i) => i.path.join(".") === "expiryDate")).toBe(true);
    const batchEarly = createBatchSchema(L, resolve).safeParse({ ...batchBase, expiryDate: "2026-08-31" });
    expect(batchEarly.error?.issues.some((i) => i.path.join(".") === "expiryDate")).toBe(true);
    expect(create.safeParse(base).success).toBe(true);
  });

  it("requires a Monday anchor for alternating-weekly and rotation groups, any weekday for a cycle group", () => {
    const patterns: Record<string, number> = {
      alt: WORK_PATTERN_TYPE.AlternatingWeekly,
      cycle: WORK_PATTERN_TYPE.Cycle,
      rotation: WORK_PATTERN_TYPE.Rotation,
    };
    const lookup = (id: string) => patterns[id];
    const single = createAssignmentSchema(L, "create", lookup);
    const batch = createBatchSchema(L, lookup);
    const cases: [string, string, boolean][] = [
      ["alt", "2026-09-02", false],
      ["alt", "2026-08-31", true],
      ["rotation", "2026-09-02", false],
      ["rotation", "2026-08-31", true],
      ["cycle", "2026-09-02", true],
    ];
    for (const [group, anchorDate, ok] of cases) {
      const label = `${group} ${anchorDate}`;
      const one = single.safeParse({ ...base, attendanceGroupId: group, anchorDate });
      expect(one.success, label).toBe(ok);
      if (!ok) expect(one.error?.issues.some((i) => i.path.join(".") === "anchorDate"), label).toBe(true);
      expect(batch.safeParse({ ...batchBase, attendanceGroupId: group, anchorDate }).success, label).toBe(ok);
    }
  });
});

describe("resolveUpdateAnchorVisible", () => {
  it("keeps the anchor when the group lookup misses, clears it once the group is confirmed weekly", () => {
    // 考勤组列表查询失败或仍在飞行时 Map.get 也会 miss；查不到不代表该组是周排，
    // 这里必须和「确知周排」区分开，否则编辑一条循环/大小周分配会静默清空已有的基准日覆盖。
    expect(resolveUpdateAnchorVisible(undefined)).toBe(true);
    expect(resolveUpdateAnchorVisible(0)).toBe(false);
  });
});

describe("periodsOverlap", () => {
  it("treats a missing or empty expiry as open-ended, counts touching edges, rejects disjoint periods", () => {
    const cases: [object, object, boolean][] = [
      [{ effectiveDate: "2026-01-01" }, { effectiveDate: "2030-01-01", expiryDate: "2030-12-31" }, true],
      [{ effectiveDate: "2026-01-01", expiryDate: "" }, { effectiveDate: "2030-06-01" }, true],
      [{ effectiveDate: "2026-01-01", expiryDate: "2026-02-01" }, { effectiveDate: "2026-02-01", expiryDate: "2026-02-28" }, true],
      [{ effectiveDate: "2026-01-01", expiryDate: "2026-02-28" }, { effectiveDate: "2026-03-01" }, false],
    ];
    for (const [a, b, expected] of cases) {
      expect(periodsOverlap(a as never, b as never), JSON.stringify([a, b])).toBe(expected);
    }
  });
});

describe("findOverriddenRuleAssignments", () => {
  const row = (id: string, source: number) => ({ id, source, effectiveDate: "2026-06-01", expiryDate: null });
  const rows = [
    row("dept", ASSIGNMENT_SOURCE.DepartmentRule),
    row("tag", ASSIGNMENT_SOURCE.TagRule),
    row("roster", ASSIGNMENT_SOURCE.Roster),
    row("manual", ASSIGNMENT_SOURCE.Manual),
  ] as never[];

  it("reports overlapping rule and roster rows, never manual ones, itself, or anything before an effective date", () => {
    const open = { effectiveDate: "2026-06-10", expiryDate: "" };
    expect(findOverriddenRuleAssignments(rows, open).map((x) => x.id)).toEqual(["dept", "tag", "roster"]);
    expect(findOverriddenRuleAssignments(rows, { effectiveDate: "2025-01-01", expiryDate: "2025-12-31" })).toEqual([]);
    expect(findOverriddenRuleAssignments(rows, open, "dept").map((x) => x.id)).toEqual(["tag", "roster"]);
    expect(findOverriddenRuleAssignments(rows, { effectiveDate: "", expiryDate: "" })).toEqual([]);
  });
});

describe("roster-sourced assignments", () => {
  it("are system-managed but not rule-generated", () => {
    expect(isSystemManaged(ASSIGNMENT_SOURCE.Roster)).toBe(true);
    expect(isRuleGenerated(ASSIGNMENT_SOURCE.Roster)).toBe(false);
    expect(isSystemManaged(ASSIGNMENT_SOURCE.TagRule)).toBe(true);
    expect(isSystemManaged(ASSIGNMENT_SOURCE.Manual)).toBe(false);
  });
});
