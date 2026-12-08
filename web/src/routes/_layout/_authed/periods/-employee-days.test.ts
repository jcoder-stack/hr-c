import { describe, expect, it } from "vitest";
import { lastPunchDate, trailingAbsenceRun } from "./-employee-days";

describe("lastPunchDate", () => {
  it("取有有效打卡的最后一天（与数组顺序无关、作废的卡不算），没有时返回空串", () => {
    expect(
      lastPunchDate([
        { date: "2026-09-10", punches: [{ voided: false }] },
        { date: "2026-09-03", punches: [{ voided: false }] },
        { date: "2026-09-20", punches: [] },
        { date: "2026-09-12", punches: [{ voided: true }] },
      ]),
    ).toBe("2026-09-10");
    expect(lastPunchDate([{ date: "2026-09-05", punches: null }])).toBe("");
  });
});

describe("trailingAbsenceRun", () => {
  const work = (date: string, absentMinutes: number, calculated = true) => ({ date, kind: 0, calculated, absentMinutes });
  const rest = (date: string) => ({ date, kind: 1, calculated: true, absentMinutes: 0 });

  it.each([
    {
      name: "只数末尾一段：月中旷工后回来上班的那段不算，休息日不打断、没核算的天跳过",
      days: [
        work("2026-11-02", 480), work("2026-11-03", 480), work("2026-11-04", 480), work("2026-11-05", 0),
        work("2026-11-06", 480), rest("2026-11-07"), rest("2026-11-08"), work("2026-11-09", 480),
        work("2026-11-10", 0, false),
      ],
      expected: { from: "2026-11-06", workdays: 2 },
    },
    {
      name: "最后一个已核算的工作日出勤了就没有",
      days: [work("2026-11-02", 480), work("2026-11-03", 480), work("2026-11-04", 0)],
      expected: null,
    },
    {
      name: "请假的工作日（不旷工）打断",
      days: [work("2026-11-02", 480), work("2026-11-03", 0), work("2026-11-04", 240), work("2026-11-05", 480)],
      expected: { from: "2026-11-04", workdays: 2 },
    },
  ])("$name", ({ days, expected }) => {
    expect(trailingAbsenceRun(days)).toEqual(expected);
  });
});
