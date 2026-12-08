import { describe, expect, it } from "vitest";
import { pickCurrentPeriod } from "./-periods";

const periods = [
  { code: "2026-08", dateFrom: "2026-08-01", dateTo: "2026-08-31" },
  { code: "2026-10", dateFrom: "2026-10-01", dateTo: "2026-10-31" },
  { code: "2026-09", dateFrom: "2026-09-01", dateTo: "2026-09-30" },
];

describe("pickCurrentPeriod", () => {
  it("takes the period containing today, else the latest one, nothing when there are none", () => {
    expect(pickCurrentPeriod(periods, "2026-09-11")?.code).toBe("2026-09");
    expect(pickCurrentPeriod(periods, "2026-12-01")?.code).toBe("2026-10");
    expect(pickCurrentPeriod([], "2026-09-11")).toBeUndefined();
  });
});
