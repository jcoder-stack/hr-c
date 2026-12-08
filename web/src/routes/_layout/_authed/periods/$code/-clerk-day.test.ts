import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { CORRECTION_KIND, CORRECTION_STATUS } from "@/components/attendance/corrections";
import { clerkDayCorrection, clerkDayFigures } from "@/routes/_layout/_authed/periods/$code/-clerk-day";

describe("clerkDayCorrection", () => {
  it("finds only an active clerk-day correction", () => {
    const active: DayDto = { corrections: [{ kind: CORRECTION_KIND.ClerkDay, status: CORRECTION_STATUS.Active }] };
    const revoked: DayDto = { corrections: [{ kind: CORRECTION_KIND.ClerkDay, status: CORRECTION_STATUS.Revoked }] };
    const other: DayDto = { corrections: [{ kind: CORRECTION_KIND.KeepSystem, status: CORRECTION_STATUS.Active }] };
    expect(clerkDayCorrection(active)).toBeDefined();
    expect(clerkDayCorrection(revoked)).toBeUndefined();
    expect(clerkDayCorrection(other)).toBeUndefined();
  });
});

describe("clerkDayFigures", () => {
  it("lists non-zero adopted figures only", () => {
    expect(clerkDayFigures({ totalWorkMinutes: 480, overtimeMinutes: 120, leaveMinutes: 0, absentMinutes: 0 })).toEqual([
      { key: "App::DayWorkMinutes", minutes: 480 },
      { key: "App::DayOvertimeMinutes", minutes: 120 },
    ]);
  });
});
