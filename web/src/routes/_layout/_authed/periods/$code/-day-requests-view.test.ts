import { describe, expect, it } from "vitest";
import { isCrossPeriod, pendingRequestCount, requestAdjustedDays, requestPeriodShare } from "./-day-requests-view";

const applied = (requestId: string, effectiveMinutes: number, effectiveDays: number) => ({
  requestId,
  effectiveMinutes,
  effectiveDays,
});
const covers = (...ids: string[]) => ids.map((id) => ({ id }));

describe("requestPeriodShare", () => {
  it("sums fractional days like the monthly report, rounded to two decimals, split per request", () => {
    const days = [
      { calculated: true, requestDetails: covers("a"), appliedRequests: [applied("a", 480, 1)] },
      { calculated: true, requestDetails: covers("a"), appliedRequests: [applied("a", 150, 0.3125)] },
      {
        calculated: true,
        requestDetails: covers("a", "b"),
        appliedRequests: [applied("a", 240, 0.5), applied("b", 240, 0.5)],
      },
      { calculated: true, requestDetails: covers("b"), appliedRequests: [applied("b", 480, 1)] },
    ];
    expect(requestPeriodShare(days, "a")).toEqual({ days: 1.81, minutes: 870, uncalculatedDays: 0, pendingDays: 0 });
    expect(requestPeriodShare(days, "b")).toEqual({ days: 1.5, minutes: 720, uncalculatedDays: 0, pendingDays: 0 });
  });

  it("counts covered days not calculated yet without a share, alongside the calculated part", () => {
    const days = [
      { calculated: true, requestDetails: covers("a"), appliedRequests: [applied("a", 480, 1)] },
      { calculated: false, requestDetails: covers("a"), appliedRequests: [] },
      { calculated: false, requestDetails: covers("a"), appliedRequests: null },
      { calculated: false, requestDetails: covers("other") },
    ];
    expect(requestPeriodShare(days, "a")).toEqual({ days: 1, minutes: 480, uncalculatedDays: 2, pendingDays: 0 });
  });

  it("skips shift mismatch days still pending like the monthly report and counts them separately", () => {
    const SHIFT_MISMATCH = 32;
    const days = [
      { calculated: true, kind: 0, issueFlags: 0, requestDetails: covers("a"), appliedRequests: [applied("a", 480, 1)] },
      {
        calculated: true,
        kind: 0,
        issueFlags: SHIFT_MISMATCH,
        requestDetails: covers("a"),
        appliedRequests: [applied("a", 240, 0.5)],
      },
    ];
    expect(requestPeriodShare(days, "a")).toEqual({ days: 1, minutes: 480, uncalculatedDays: 0, pendingDays: 1 });
  });
});

describe("isCrossPeriod", () => {
  const period = { dateFrom: "2026-09-01", dateTo: "2026-09-30" };

  it("is false inside the period, including its edges, and true when either end falls outside", () => {
    expect(isCrossPeriod({ dateFrom: "2026-09-01", dateTo: "2026-09-30" }, period)).toBe(false);
    expect(isCrossPeriod({ dateFrom: "2026-08-30", dateTo: "2026-09-02" }, period)).toBe(true);
    expect(isCrossPeriod({ dateFrom: "2026-09-29", dateTo: "2026-10-02" }, period)).toBe(true);
  });
});

describe("requestAdjustedDays", () => {
  const adjusted = (requestId: string, rawMinutes: number, effectiveMinutes: number, reasons?: number[]) => ({
    requestId,
    rawMinutes,
    effectiveMinutes,
    adjustment: reasons ? { reasons } : undefined,
  });

  it("lists only the days where this request was adjusted, in order, keeping an underived reason", () => {
    const days = [
      { date: "2026-09-02", appliedRequests: [adjusted("a", 30, 60, [1])] },
      { date: "2026-09-03", appliedRequests: [adjusted("a", 480, 480)] },
      { date: "2026-09-04", appliedRequests: [adjusted("b", 20, 30, [0]), adjusted("a", 65, 90, [])] },
      { date: "2026-09-05", appliedRequests: null },
    ];
    expect(requestAdjustedDays(days, "a")).toEqual([
      { date: "2026-09-02", rawMinutes: 30, effectiveMinutes: 60, adjustment: { reasons: [1] } },
      { date: "2026-09-04", rawMinutes: 65, effectiveMinutes: 90, adjustment: { reasons: [] } },
    ]);
    expect(requestAdjustedDays([{ date: "2026-09-02", appliedRequests: null }], "a")).toEqual([]);
  });
});

describe("pendingRequestCount", () => {
  it("counts only requests still in approval, makeups included", () => {
    // 0 已通过、1 已撤销、2 审批中、3 已驳回：驳回和撤销的不会再变成计入，不算待审核
    const requests = [{ status: 0 }, { status: 2 }, { status: 3 }, { status: 2 }];
    const makeups = [{ status: 2 }, { status: 1 }];
    expect(pendingRequestCount(requests, makeups)).toBe(3);
    expect(pendingRequestCount(undefined, null)).toBe(0);
  });
});
