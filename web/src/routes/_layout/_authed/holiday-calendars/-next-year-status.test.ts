import { describe, expect, it } from "vitest";
import type { JcStackAttendancePolicyNextYearCalendarStatusDto as Status } from "@/api/models";
import { nextYearCalendarNotice } from "./-next-year-status";

const NOT_FETCHED = 0 as const;
const NOT_PUBLISHED = 1 as const;
const INCOMPLETE = 2 as const;
const COMPLETE = 3 as const;

function status(overrides: Partial<Status>): Status {
  return {
    year: 2027,
    inWindow: true,
    yearStarted: false,
    calendarReady: false,
    arrangementState: NOT_PUBLISHED,
    lastAttemptAtUtc: null,
    lastError: null,
    notFilledReason: 0,
    ...overrides,
  };
}

describe("nextYearCalendarNotice", () => {
  it("shows nothing outside the window, once the calendar is ready, or before the status has loaded", () => {
    expect(nextYearCalendarNotice(status({ inWindow: false }))).toBeNull();
    expect(nextYearCalendarNotice(status({ calendarReady: true }))).toBeNull();
    expect(nextYearCalendarNotice(undefined)).toBeNull();
  });

  it("says pending before the arrangement is complete, or reports the last error", () => {
    for (const arrangementState of [NOT_FETCHED, NOT_PUBLISHED, INCOMPLETE]) {
      expect(nextYearCalendarNotice(status({ arrangementState }))?.messageKey, `state ${arrangementState}`).toBe(
        "App::NextYearCalendar:Pending",
      );
    }
    expect(nextYearCalendarNotice(status({ lastError: "timeout" }))?.messageKey).toBe(
      "App::NextYearCalendar:FetchFailed",
    );
  });

  it("ignores a stale error once the arrangement is complete", () => {
    expect(
      nextYearCalendarNotice(
        status({ arrangementState: COMPLETE, lastError: "timeout", notFilledReason: 1 }),
      )?.messageKey,
    ).toBe("App::NextYearCalendar:NotFilled");
  });

  it("falls back to a check-the-calendar notice when published with no reason", () => {
    expect(
      nextYearCalendarNotice(status({ arrangementState: COMPLETE, notFilledReason: 0 }))?.messageKey,
    ).toBe("App::NextYearCalendar:NotYetFilled");
  });

  it("escalates to a warning once the target year has started", () => {
    expect(nextYearCalendarNotice(status({ yearStarted: true }))?.level).toBe("warning");
  });
});
