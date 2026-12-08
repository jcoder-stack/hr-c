import { describe, expect, it } from "vitest";
import {
  dateRanges,
  MAX_BATCH_EMPLOYEES,
  overrideRequests,
  rangeSummary,
  rangeText,
  FOLLOW_GROUP,
} from "./-schedule-anomalies";
import { overrideBody } from "./-schedule-batch-dialog";
import { OVERRIDE_KIND } from "@/routes/_layout/_authed/schedules/-roster";

describe("dateRanges", () => {
  it("连续的日子合成一段，断开的另起一段", () => {
    expect(dateRanges(["2026-07-20", "2026-07-01", "2026-07-02", "2026-07-03"])).toEqual([
      { from: "2026-07-01", to: "2026-07-03" },
      { from: "2026-07-20", to: "2026-07-20" },
    ]);
    expect(rangeText(["2026-07-01", "2026-07-02", "2026-07-20"])).toBe("7/1–7/2、7/20");
  });

  it("标题只列前三段，多出的段标成截断", () => {
    expect(rangeSummary(["2026-11-01", "2026-11-08", "2026-11-15"])).toEqual({ text: "11/1、11/8、11/15", truncated: false });
    expect(rangeSummary(["2026-11-01", "2026-11-02", "2026-11-08", "2026-11-15", "2026-11-22"])).toEqual({
      text: "11/1–11/2、11/8、11/15",
      truncated: true,
    });
  });
});

describe("overrideRequests", () => {
  it("同一段同一班次的人合一批，不连续的日子拆开，不把中间的日子一起改掉", () => {
    const requests = overrideRequests([
      { employeeId: "a", dates: ["2026-07-01", "2026-07-02", "2026-07-20"], shiftId: "night" },
      { employeeId: "b", dates: ["2026-07-01", "2026-07-02"], shiftId: "night" },
      { employeeId: "c", dates: ["2026-07-01", "2026-07-02"], shiftId: null },
    ]);
    expect(requests.map((r) => [r.from, r.to, r.shiftId, r.employeeIds])).toEqual([
      ["2026-07-01", "2026-07-02", "night", ["a", "b"]],
      ["2026-07-20", "2026-07-20", "night", ["a"]],
      ["2026-07-01", "2026-07-02", null, ["c"]],
    ]);
  });

  it("一批人数不超过后端上限", () => {
    const many = Array.from({ length: MAX_BATCH_EMPLOYEES + 1 }, (_, i) => ({
      employeeId: `e${i}`,
      dates: ["2026-07-01"],
      shiftId: "s",
    }));
    expect(overrideRequests(many).map((r) => r.employeeIds.length)).toEqual([MAX_BATCH_EMPLOYEES, 1]);
  });
});

describe("overrideBody", () => {
  it.each([
    [FOLLOW_GROUP, OVERRIDE_KIND.ScheduledWorkday, undefined],
    ["night", OVERRIDE_KIND.ScheduledWorkday, "night"],
    [null, OVERRIDE_KIND.RestDay, undefined],
  ])("%s 写成 kind %s、班次 %s：随考勤组不带班次，交给后端按当天所在的组取", (shiftId, kind, sentShift) => {
    const body = overrideBody({ key: "k", from: "2026-11-01", to: "2026-11-01", shiftId, employeeIds: ["a"] });
    expect(body.kind).toBe(kind);
    expect(body.shiftId).toBe(sentShift);
  });
});
