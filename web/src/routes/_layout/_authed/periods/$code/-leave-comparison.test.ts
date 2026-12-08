import { describe, expect, it } from "vitest";
import {
  basisParts,
  COMPARISON_STATUS,
  comparisonState,
  DURATION_SIDE,
  signedMinutes,
} from "@/routes/_layout/_authed/periods/$code/-leave-comparison";

describe("comparisonState", () => {
  it.each([
    [{ status: COMPARISON_STATUS.Pending }, "pending"],
    // 选过、企微后来改了时长：后端回到待确认，带着选择时的企微时长
    [{ status: COMPARISON_STATUS.Pending, staleStatedText: "2小时" }, "stale"],
    [{ status: COMPARISON_STATUS.Decided, decision: { side: DURATION_SIDE.Stated } }, "stated"],
    [{ status: COMPARISON_STATUS.Decided, decision: { side: DURATION_SIDE.System } }, "system"],
  ] as const)("%o → %s", (item, state) => {
    expect(comparisonState(item)).toBe(state);
  });
});

describe("signedMinutes", () => {
  it.each([
    [60, "+60"],
    [-30, "−30"],
    [0, "0"],
  ])("%d → %s", (minutes, text) => {
    expect(signedMinutes(minutes, String)).toBe(text);
  });
});

describe("basisParts", () => {
  const L = (key: string, ...args: unknown[]) => [key.replace("App::LeaveComparison:", ""), ...args].join("|");
  const format = (m: number) => `${m}m`;

  it("一天内：只写有的那几项，口径原因接在最后", () => {
    const item = {
      basis: { shiftStartLocal: "08:53", shiftEndLocal: "18:23", shiftShifted: true, inShiftStartLocal: "13:30", inShiftEndLocal: "18:23", afterShiftMinutes: 7, inShiftMinutes: 293 },
    };
    expect(basisParts(item, L, format, null)).toEqual([
      "BasisShiftShifted|08:53|18:23",
      "BasisInShift|13:30|18:23",
      "BasisAfter|7m",
      "BasisInShiftMinutes|293m",
    ]);
    expect(basisParts(item, L, format, "起步 1 小时").at(-1)).toBe("起步 1 小时");
  });

});
