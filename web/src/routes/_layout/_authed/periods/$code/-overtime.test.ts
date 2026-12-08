import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { dayFigureMetrics, overtimeBreakdown, periodShowsOvertime } from "@/routes/_layout/_authed/periods/$code/-overtime";

describe("periodShowsOvertime", () => {
  it.each([
    { name: "no overtime anywhere", summary: { overtimeMinutes: 0 }, days: [{ overtimeMinutes: 0 }, {}], shown: false },
    { name: "missing summary and days", summary: undefined, days: [], shown: false },
    { name: "month total has overtime", summary: { overtimeMinutes: 90 }, days: [], shown: true },
    { name: "one day has overtime", summary: { overtimeMinutes: 0 }, days: [{}, { overtimeMinutes: 30 }], shown: true },
  ])("$name → $shown", ({ summary, days, shown }) => {
    expect(periodShowsOvertime(summary, days)).toBe(shown);
  });
});

describe("dayFigureMetrics", () => {
  const day: DayDto = { overtimeMinutes: 120, rawFigures: { overtimeMinutes: 60 } };
  const overtime = (show: boolean) => dayFigureMetrics(show).find((m) => m.key === "App::DayOvertimeMinutes");

  it("adds overtime with effective and raw values only when shown", () => {
    expect(overtime(false)).toBeUndefined();
    expect(overtime(true)?.effective(day)).toBe(120);
    expect(overtime(true)?.raw(day)).toBe(60);
  });
});

describe("overtimeBreakdown", () => {
  const span = (start: string, end: string) => ({ startLocal: `2026-09-01T${start}:00`, endLocal: end });

  it("reports the counted spans, the unrounded total and the rule in force", () => {
    const b = overtimeBreakdown(
      { spans: [span("18:00", "2026-09-01T21:58:00")], measuredMinutes: 238, roundingMinutes: 30, roundingMode: 2 },
      "2026-09-01",
    );
    expect(b).toEqual({
      spans: [{ start: "18:00", end: "21:58", endNextDay: false }],
      measuredMinutes: 238,
      precision: { key: "App::OvertimeRoundingHalfHour" },
      modeKey: "App::RoundingMode:Down",
      capMinutes: undefined,
    });
  });

  it.each([
    { name: "no rounding has no mode", rounding: 0, mode: 2 as const, precision: { key: "App::OvertimeRoundingNone" }, modeKey: undefined },
    { name: "legacy step keeps its minutes", rounding: 15, mode: 1 as const, precision: { key: "App::OvertimeRoundingOther", arg: 15 }, modeKey: "App::RoundingMode:Nearest" },
  ])("$name", ({ rounding, mode, precision, modeKey }) => {
    const b = overtimeBreakdown({ spans: [span("18:00", "2026-09-01T20:00:00")], roundingMinutes: rounding, roundingMode: mode }, "2026-09-01");
    expect(b?.precision).toEqual(precision);
    expect(b?.modeKey).toBe(modeKey);
  });

  it.each([
    { rounding: 60, tolerance: 5, expected: 5 },
    { rounding: 0, tolerance: 5, expected: undefined },
    { rounding: 60, tolerance: null, expected: undefined },
  ])("tolerance $tolerance with step $rounding reads $expected", ({ rounding, tolerance, expected }) => {
    const b = overtimeBreakdown(
      { spans: [span("18:00", "2026-09-01T19:55:00")], roundingMinutes: rounding, roundingMode: 2, roundingToleranceMinutes: tolerance },
      "2026-09-01",
    );
    expect(b?.toleranceMinutes).toBe(expected);
  });

  it("marks a span ending after midnight and keeps the daily cap", () => {
    const b = overtimeBreakdown(
      { spans: [span("18:00", "2026-09-02T01:30:00")], roundingMinutes: 30, roundingMode: 2, dailyCapMinutes: 240 },
      "2026-09-01",
    );
    expect(b?.spans[0].endNextDay).toBe(true);
    expect(b?.capMinutes).toBe(240);
  });

  it("shows nothing without counted spans", () => {
    expect(overtimeBreakdown(undefined, "2026-09-01")).toBeNull();
    expect(overtimeBreakdown({ spans: [], measuredMinutes: 0 }, "2026-09-01")).toBeNull();
  });
});
