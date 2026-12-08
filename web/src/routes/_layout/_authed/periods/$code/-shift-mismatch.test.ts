import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { mismatchedPunches } from "./-shift-mismatch";

const day: DayDto = {
  date: "2026-07-14",
  issueFlags: 32,
  segments: [{ index: 0, checkInLocal: "2026-07-14T08:07:00", checkOutLocal: "2026-07-14T19:49:00" }],
  punches: [
    { id: "a", atLocal: "2026-07-14T02:11:00", side: 1 },
    { id: "b", atLocal: "2026-07-14T08:07:00", side: 1 },
    { id: "c", atLocal: "2026-07-14T19:49:00", side: 0 },
  ],
};

describe("mismatchedPunches", () => {
  it("找出被当作上班卡的下班卡、被当作下班卡的上班卡；没被挑中的卡不算", () => {
    expect(mismatchedPunches(day)).toEqual([
      { atLocal: "2026-07-14T08:07:00", side: 1, usedAs: 0 },
      { atLocal: "2026-07-14T19:49:00", side: 0, usedAs: 1 },
    ]);
  });

  it("作废、被取代或没有上下班信息的卡不算", () => {
    const punches = (day.punches ?? []).map((p) => (p.id === "b" ? { ...p, side: undefined } : p.id === "c" ? { ...p, voided: true } : p));
    expect(mismatchedPunches({ ...day, punches })).toEqual([]);
  });

  it("后端没判班次与打卡不符的天不给这条说明：游离卡被按时刻挑中（emp04a 7/31 早退）不算对不上", () => {
    const strayDay: DayDto = {
      date: "2026-07-31",
      issueFlags: 2,
      segments: [{ index: 0, checkInLocal: "2026-07-31T08:37:00", checkOutLocal: "2026-07-31T17:29:00" }],
      punches: [
        { id: "a", atLocal: "2026-07-31T08:37:00", side: 0 },
        { id: "b", atLocal: "2026-07-31T17:29:00", side: 0 },
      ],
    };
    expect(mismatchedPunches(strayDay)).toEqual([]);
  });
});
