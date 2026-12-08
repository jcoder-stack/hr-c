import { describe, expect, it } from "vitest";
import { periodEmploymentDates } from "./-employments";

describe("periodEmploymentDates", () => {
  it("uses the only span that intersects the period, falling back to the current span when none was sent", () => {
    const current = { hireDate: "2026-09-15", leaveDate: null };
    expect(
      periodEmploymentDates({ ...current, spans: [{ hireDate: "2013-01-01", leaveDate: "2026-09-05" }] }),
    ).toEqual({ hireDate: "2013-01-01", leaveDate: "2026-09-05" });
    expect(periodEmploymentDates({ ...current, spans: [] })).toEqual(current);
    expect(periodEmploymentDates({ ...current })).toEqual(current);
  });
});
