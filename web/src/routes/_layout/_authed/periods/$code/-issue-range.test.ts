import { describe, expect, it } from "vitest";
import { clampIssueRange } from "@/routes/_layout/_authed/periods/$code/-issue-range";

describe("clampIssueRange", () => {
  it.each([
    [{}, ["2026-09-01", "2026-09-30"]],
    [{ From: "", To: "" }, ["2026-09-01", "2026-09-30"]],
    [{ From: "2026-09-10", To: "2026-09-12" }, ["2026-09-10", "2026-09-12"]],
    [{ From: "2026-08-20", To: "2026-10-05" }, ["2026-09-01", "2026-09-30"]],
    [{ To: "2026-09-15" }, ["2026-09-01", "2026-09-15"]],
  ])("%o → %o", (params, [from, to]) => {
    expect(clampIssueRange("2026-09-01", "2026-09-30", params)).toEqual({ from, to });
  });

  it("周期区间未知时两端都不给，查询保持挂起", () => {
    expect(clampIssueRange(undefined, "2026-09-30", { From: "2026-09-10" })).toEqual({ from: undefined, to: undefined });
  });
});
