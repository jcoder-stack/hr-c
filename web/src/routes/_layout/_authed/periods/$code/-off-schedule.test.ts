import { describe, expect, it } from "vitest";
import type { JcStackAttendancePolicyShiftDto as ShiftDto } from "@/api/models";
import {
  coverageShortfall,
  defaultDate,
  splitByGroup,
} from "@/routes/_layout/_authed/periods/$code/-off-schedule";

type Shift = Pick<ShiftDto, "type" | "segments" | "lateToleranceMinutes" | "earlyLeaveToleranceMinutes">;

const dayShift: Shift = {
  type: 0,
  segments: [{ index: 0, start: "08:00:00", end: "17:30:00" }],
  lateToleranceMinutes: 5,
  earlyLeaveToleranceMinutes: 5,
};

const nightShift: Shift = {
  type: 0,
  segments: [{ index: 0, start: "20:00:00", end: "1.06:00:00" }],
  lateToleranceMinutes: 0,
  earlyLeaveToleranceMinutes: 0,
};

describe("coverageShortfall", () => {
  it.each([
    ["早到晚走", ["07:50", "17:40"], false],
    ["迟到超容许", ["08:20", "17:40"], true],
    ["迟到在容许内", ["08:05", "17:40"], false],
    ["早退超容许", ["07:50", "12:02"], true],
    ["只有一张卡", ["08:31"], true],
    ["带日期的本地时刻", ["2026-09-20T07:58:12", "2026-09-20T17:31:00"], false],
  ])("固定班 08:00–17:30、容许 5 分：%s", (_, punches, expected) => {
    expect(coverageShortfall(punches, dayShift)).toBe(expected);
  });

  it.each([
    ["次日早上下班", ["2026-09-20T19:55:00", "2026-09-21T06:05:00"], false],
    ["当晚就走了", ["2026-09-20T19:55:00", "2026-09-20T23:30:00"], true],
  ])("下班在次日的固定班按次日比：%s", (_, punches, expected) => {
    expect(coverageShortfall(punches, nightShift, "2026-09-20")).toBe(expected);
  });

  it.each([1, 2] as const)("弹性班与自由打卡班不提示（type %i）", (type) => {
    expect(coverageShortfall(["10:00"], { ...dayShift, type })).toBe(false);
  });
});

describe("splitByGroup", () => {
  it("把没有考勤组的人单列", () => {
    const rows = [
      { id: "a", attendanceGroupId: "g1" },
      { id: "b", attendanceGroupId: null },
      { id: "c" },
      { id: "d", attendanceGroupId: "g2" },
    ];
    const { withGroup, noGroup } = splitByGroup(rows);
    expect(withGroup.map((row) => row.id)).toEqual(["a", "d"]);
    expect(noGroup.map((row) => row.id)).toEqual(["b", "c"]);
  });
});

describe("defaultDate", () => {
  it.each([
    ["第一个还有待处理的日子", [{ date: "2026-09-20", pending: 0 }, { date: "2026-09-26", pending: 3 }], "2026-09-26"],
    ["全部处理完时取第一天", [{ date: "2026-09-20", pending: 0 }, { date: "2026-09-26", pending: 0 }], "2026-09-20"],
    ["没有日子", [], null],
  ])("%s", (_, dates, expected) => {
    expect(defaultDate(dates)).toBe(expected);
  });
});
