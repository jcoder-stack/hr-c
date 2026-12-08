import { describe, expect, it } from "vitest";
import { ADJUSTMENT_REASON, adjustmentReasons, adjustmentText } from "./request-adjustment";

/** 单位给定值，其余词条回显键与参数：测的是原因的选择与组合，不是文案本身。 */
const L = (key: string, ...args: unknown[]) => {
  if (key === "App::UnitHour") return "h";
  if (key === "App::UnitMinute") return "m";
  return args.length > 0 ? `${key}(${args.join(",")})` : key;
};

describe("adjustmentReasons", () => {
  it("returns nothing when not adjusted, and treats an adjustment without reasons as unexplained", () => {
    expect(adjustmentReasons(undefined)).toEqual([]);
    expect(adjustmentReasons(null)).toEqual([]);
    expect(adjustmentReasons({ reasons: [] })).toEqual([ADJUSTMENT_REASON.Unexplained]);
    expect(adjustmentReasons({ reasons: null })).toEqual([ADJUSTMENT_REASON.Unexplained]);
  });
});

describe("adjustmentText", () => {
  it("explains each reason and combines them in the backend's order", () => {
    type Args = Parameters<typeof adjustmentText>;
    const SEP = "App::AdjustReasonSeparator";
    const cases: [string, Args[0], number, string, number | undefined, string | null][] = [
      ["rounding up with step", { reasons: [0], roundingMinutes: 30, roundingMode: 0 }, 60, "病假", undefined, "App::AdjustReasonRounding(30,App::RoundingMode:Up)"],
      ["minimum names kind and duration", { reasons: [1], minimumMinutes: 90 }, 90, "事假", undefined, "App::AdjustReasonMinimum(事假,1 h 30 m)"],
      ["contiguous chain shares the minimum", { reasons: [5], minimumMinutes: 60, chainMinutes: 50 }, 40, "事假", 30, "App::AdjustReasonContiguousMinimum(事假,1 h,50 m,10 m)"],
      ["fragmented edge times", { reasons: [6], startLocal: "09:00", endLocal: "09:59" }, 59, "事假", undefined, "App::AdjustReasonFragmentedTime(09:00,09:59)"],
      ["fragmented without times", { reasons: [6] }, 59, "事假", undefined, "App::AdjustReasonFragmentedTimeBare"],
      [
        "fragmented stays in front of the minimum",
        { reasons: [6, 1], minimumMinutes: 60, startLocal: "09:10", endLocal: "09:40" },
        60,
        "事假",
        undefined,
        `App::AdjustReasonFragmentedTimeWithOthers(09:10,09:40)${SEP}App::AdjustReasonMinimum(事假,1 h)`,
      ],
      [
        "fragmented and raised does not say counted as-is",
        { reasons: [6, 1], minimumMinutes: 60 },
        60,
        "事假",
        59,
        `App::AdjustReasonFragmentedTimeBareWithOthers${SEP}App::AdjustReasonMinimum(事假,1 h)`,
      ],
      ["minimum capped by free time uses counted duration", { reasons: [2], minimumMinutes: 120 }, 90, "事假", undefined, "App::AdjustReasonMinimumLimited(1.5 h)"],
      [
        "combined in backend order",
        { reasons: [1, 0], minimumMinutes: 60, roundingMinutes: 30, roundingMode: 0 },
        90,
        "年假",
        undefined,
        `App::AdjustReasonMinimum(年假,1 h)${SEP}App::AdjustReasonRounding(30,App::RoundingMode:Up)`,
      ],
    ];
    for (const [label, adjustment, minutes, kind, raw, expected] of cases) {
      expect(adjustmentText(adjustment, minutes, kind, L, raw), label).toBe(expected);
    }
  });
});
