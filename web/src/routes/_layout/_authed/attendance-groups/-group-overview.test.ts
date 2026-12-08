import { describe, expect, it } from "vitest";
import { emptyOvertimeRules, type OvertimeRuleValue } from "@/routes/_layout/_authed/attendance-groups/-group-form";
import {
  absenceLadder,
  overtimeDigest,
  shiftCellName,
} from "@/routes/_layout/_authed/attendance-groups/-group-overview";

const rule = (overrides: Partial<OvertimeRuleValue> = {}): Omit<OvertimeRuleValue, "category"> => ({
  compensation: "0",
  multiplier: 1,
  roundingMinutes: "30",
  roundingMode: "2",
  dailyCapMinutes: Number.NaN,
  minimumMinutes: 30,
  roundingToleranceMinutes: Number.NaN,
  ...overrides,
});

const rules = (...rows: Omit<OvertimeRuleValue, "category">[]) =>
  emptyOvertimeRules().map((blank, index) => ({ ...blank, ...rows[index] }));

describe("absenceLadder", () => {
  it.each([
    [60, 1, true],
    [0, 30, true],
    [Number.NaN, Number.NaN, false],
    [60, Number.NaN, false],
  ])("宽限 %s、步长 %s → 有规则 %s", (grace, step, on) => {
    expect(absenceLadder(grace, step).on).toBe(on);
  });
});

describe("overtimeDigest", () => {
  it("没开统计加班时不看规则", () => {
    expect(overtimeDigest(false, rules(rule(), rule(), rule())).kind).toBe("off");
  });

  it("三类相同合并成一份", () => {
    expect(overtimeDigest(true, rules(rule(), rule(), rule())).kind).toBe("same");
  });

  it("不取整时取整方式不同也算相同", () => {
    const digest = overtimeDigest(
      true,
      rules(rule({ roundingMinutes: "0", roundingMode: "" }), rule({ roundingMinutes: "0" }), rule({ roundingMinutes: "0" })),
    );
    expect(digest.kind).toBe("same");
  });

  it.each<[string, Partial<OvertimeRuleValue>]>([
    ["倍率", { multiplier: 2 }],
    ["起步", { minimumMinutes: Number.NaN }],
    ["取整容忍", { roundingToleranceMinutes: 5 }],
    ["单日上限", { dailyCapMinutes: 240 }],
    ["补偿方式", { compensation: "1" }],
  ])("%s不同就分三列", (_, change) => {
    expect(overtimeDigest(true, rules(rule(), rule(change), rule())).kind).toBe("differ");
  });
});

describe("shiftCellName", () => {
  it.each([
    ["职能班 09:00-18:30", "职能班"],
    ["一车间晚班 20:00-次日06:00", "一车间晚班"],
    ["四段 11:40", "四段 11:40"],
    ["09:00-18:30", "09:00-18:30"],
  ])("%s → %s", (name, expected) => {
    expect(shiftCellName(name)).toBe(expected);
  });
});
