import type { JcStackAttendancePolicyHolidayEntryDto } from "@/api/models";
import { describe, expect, it } from "vitest";
import {
  applyRange,
  applyPrefill,
  planPrefill,
  toExclusionSet,
  toEntryMap,
} from "./-calendar";

describe("applyRange", () => {
  it("整段日期都标上（起止写反时自动交换），类型为 null 时清除，不改动传入的 map 与排除集合", () => {
    const { map } = applyRange(new Map(), new Set(), "2026-10-03", "2026-10-01", 0, "国庆");
    expect([...map.keys()]).toEqual(["2026-10-01", "2026-10-02", "2026-10-03"]);

    const original = toEntryMap([{ date: "2026-10-01", type: 0, description: "国庆" }]);
    const originalExclusions = toExclusionSet(["2026-12-25"]);
    expect(applyRange(original, originalExclusions, "2026-10-01", "2026-10-01", null, "").map.size).toBe(0);
    applyRange(original, originalExclusions, "2026-10-01", "2026-10-02", 1, "公司放假");
    expect(original.size).toBe(1);
    expect(original.get("2026-10-01")).toEqual({ type: 0, description: "国庆", source: 0 });
    expect(originalExclusions.size).toBe(1);
  });

  it("清除已有条目记一条排除，清除空日期不记，给被排除的日期设条目会撤掉排除", () => {
    const map = toEntryMap([{ date: "2026-06-20", type: 0, description: "端午", source: 1 }]);
    const cleared = applyRange(map, new Set(), "2026-06-20", "2026-06-20", null, "");
    expect(cleared.map.has("2026-06-20")).toBe(false);
    expect(cleared.exclusions.has("2026-06-20")).toBe(true);

    expect(applyRange(new Map(), new Set(), "2026-06-20", "2026-06-20", null, "").exclusions.size).toBe(0);

    const set = applyRange(new Map(), toExclusionSet(["2026-06-20"]), "2026-06-20", "2026-06-20", 0, "端午");
    expect(set.map.get("2026-06-20")?.source).toBe(0);
    expect(set.exclusions.size).toBe(0);
  });
});

describe("planPrefill / applyPrefill", () => {
  const statutory: JcStackAttendancePolicyHolidayEntryDto[] = [
    { date: "2026-06-19", type: 0, description: "端午节（休）" },
    { date: "2026-06-20", type: 3, description: "端午节（休）" },
    { date: "2026-10-01", type: 0, description: "国庆节（休）" },
  ];
  const dates = (plan: { date: string }[]) => plan.map((p) => p.date);

  it("跳过排除日、人工条目、内容一致的预填条目与别的年份；开了覆盖开关则人工与排除都纳入", () => {
    // 2026-06-20：业务上定为上班日，预填以前每次都会把它补回来
    expect(dates(planPrefill(new Map(), toExclusionSet(["2026-06-20"]), 2026, statutory))).toEqual([
      "2026-06-19",
      "2026-10-01",
    ]);

    const manualAndStale = toEntryMap([
      { date: "2026-06-19", type: 1, description: "公司放假", source: 0 },
      { date: "2026-10-01", type: 0, description: "旧名字", source: 1 },
    ]);
    expect(dates(planPrefill(manualAndStale, new Set(), 2026, statutory))).toEqual(["2026-06-20", "2026-10-01"]);

    const same = toEntryMap([{ date: "2026-10-01", type: 0, description: "国庆节（休）", source: 1 }]);
    expect(dates(planPrefill(same, new Set(), 2026, statutory))).toEqual(["2026-06-19", "2026-06-20"]);

    const manual = toEntryMap([{ date: "2026-06-19", type: 1, description: "公司放假", source: 0 }]);
    expect(dates(planPrefill(manual, toExclusionSet(["2026-06-20"]), 2026, statutory, true))).toEqual([
      "2026-06-19",
      "2026-06-20",
      "2026-10-01",
    ]);

    expect(planPrefill(new Map(), new Set(), 2027, statutory)).toEqual([]);
  });

  it("确认的写成预填条目，取消的记成排除，再算一次那天不会再被问", () => {
    const plan = planPrefill(new Map(), new Set(), 2026, statutory);
    const { map, exclusions } = applyPrefill(new Map(), new Set(), plan, new Set(["2026-06-19", "2026-10-01"]));

    expect(map.get("2026-06-19")).toEqual({ type: 0, description: "端午节（休）", source: 1 });
    expect(map.has("2026-06-20")).toBe(false);
    expect(exclusions.has("2026-06-20")).toBe(true);
    expect(planPrefill(map, exclusions, 2026, statutory)).toEqual([]);
  });
});
