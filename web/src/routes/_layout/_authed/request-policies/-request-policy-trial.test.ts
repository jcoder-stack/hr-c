import { describe, expect, it } from "vitest";
import { applyHourPolicy, policyTrial } from "@/routes/_layout/_authed/request-policies/-request-policy-trial";

const hours = {
  kind: "0",
  unit: "0",
  durationBasis: "0",
  minimumMinutes: 0,
  roundingMinutes: 0,
  roundingMode: "0",
  minimumHalfDays: "0",
};

describe("applyHourPolicy", () => {
  it.each([
    ["不足起步按起步计", { minimumMinutes: 60, roundingMinutes: 1 }, 20, 60],
    ["起步以上不取整按实际", { minimumMinutes: 60, roundingMinutes: 1 }, 85, 85],
    ["30 分钟向上", { roundingMinutes: 30, roundingMode: "0" }, 85, 90],
    ["30 分钟四舍五入：差一半以上进位", { roundingMinutes: 30, roundingMode: "1" }, 75, 90],
    ["30 分钟四舍五入：不到一半舍去", { roundingMinutes: 30, roundingMode: "1" }, 70, 60],
    ["30 分钟向下", { roundingMinutes: 30, roundingMode: "2" }, 85, 60],
    ["向下取整后仍不低于起步", { minimumMinutes: 60, roundingMinutes: 60, roundingMode: "2" }, 50, 60],
    ["原始为 0 不起步", { minimumMinutes: 60 }, 0, 0],
  ])("%s", (_, override, raw, expected) => {
    expect(applyHourPolicy({ ...hours, ...override }, raw)).toBe(expected);
  });
});

describe("policyTrial", () => {
  it("按小时：原因区分起步、取整与按实际", () => {
    const rows = policyTrial({ ...hours, minimumMinutes: 60, roundingMinutes: 30 });
    expect(rows.map((r) => [r.raw, r.counted, r.reason])).toEqual([
      [20, 60, "minimum"],
      [60, 60, "actual"],
      [85, 90, "rounding"],
      [130, 150, "rounding"],
    ]);
  });

  it.each([
    ["不起步按实际", "0", [60, 270, 480]],
    ["0.5 天：碰到的半天整段计", "1", [240, 480, 480]],
    ["1 天：请了就按全天", "2", [480, 480, 480]],
  ])("按天 %s", (_, minimumHalfDays, counted) => {
    const rows = policyTrial({ ...hours, unit: "1", minimumHalfDays });
    expect(rows.slice(0, 3).map((r) => r.counted)).toEqual(counted);
  });

  it.each([
    ["0", 0],
    ["1", 480],
  ])("按天时休息日只在按自然日（%s）时计一天", (durationBasis, counted) => {
    const rows = policyTrial({ ...hours, unit: "1", durationBasis });
    expect(rows.at(-1)?.counted).toBe(counted);
  });

  it("外出没有按天，单位字段即使是 1 也按小时算", () => {
    const rows = policyTrial({ ...hours, kind: "1", unit: "1", minimumMinutes: 60 });
    expect(rows[0]).toMatchObject({ raw: 20, counted: 60, reason: "minimum" });
  });
});
