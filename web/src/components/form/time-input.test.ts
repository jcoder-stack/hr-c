import { describe, expect, it } from "vitest";
import { normalizeTime, resolveTimeOnBlur } from "./time-input";

describe("normalizeTime", () => {
  it("一两位数字按小时、三四位按时分理解，越界与空值整理不出来", () => {
    const cases: [string, string | null][] = [
      ["9", "09:00"],
      ["930", "09:30"],
      ["17:30", "17:30"],
      ["2400", null],
      ["", null],
    ];
    for (const [input, expected] of cases) expect(normalizeTime(input), input).toBe(expected);
  });
});

describe("resolveTimeOnBlur", () => {
  it("整理得出来就用整理后的值，清空照办，整理不出来保留原值（跨天打卡段正好长成这样）", () => {
    expect(resolveTimeOnBlur("930", "08:00")).toBe("09:30");
    expect(resolveTimeOnBlur("", "08:00")).toBe("");
    expect(resolveTimeOnBlur("1.06:00", "1.06:00")).toBe("1.06:00");
    expect(resolveTimeOnBlur("99:99", "08:00")).toBe("08:00");
  });
});
