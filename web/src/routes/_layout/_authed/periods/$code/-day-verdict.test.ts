import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";
import { dayIssues, workFigureState } from "@/routes/_layout/_authed/periods/$code/-day-verdict";

const { Late, EarlyLeave, MissingCheckIn, MissingCheckOut, Absent, ShiftMismatch } = ISSUE_FLAG;

describe("dayIssues", () => {
  it("lists each anomaly on its own segment when several coincide", () => {
    const day = {
      issueFlags: Late | EarlyLeave | MissingCheckIn | MissingCheckOut,
      segments: [
        {
          index: 1,
          expectedStartLocal: "2026-10-21T13:10:00",
          expectedEndLocal: "2026-10-21T17:20:00",
          checkOutLocal: "2026-10-21T16:55:00",
          earlyLeaveMinutes: 25,
          flags: EarlyLeave | MissingCheckIn,
        },
        {
          index: 0,
          expectedStartLocal: "2026-10-21T08:00:00",
          expectedEndLocal: "2026-10-21T11:50:00",
          checkInLocal: "2026-10-21T08:12:00",
          lateMinutes: 12,
          flags: Late | MissingCheckOut,
        },
      ],
    } as DayDto;
    expect(dayIssues(day)).toEqual([
      { kind: "late", flag: Late, minutes: 12, expectedLocal: "2026-10-21T08:00:00", actualLocal: "2026-10-21T08:12:00" },
      { kind: "earlyLeave", flag: EarlyLeave, minutes: 25, expectedLocal: "2026-10-21T17:20:00", actualLocal: "2026-10-21T16:55:00" },
      { kind: "missingCheckIn", flag: MissingCheckIn, minutes: undefined, expectedLocal: "2026-10-21T13:10:00", actualLocal: undefined },
      { kind: "missingCheckOut", flag: MissingCheckOut, minutes: undefined, expectedLocal: "2026-10-21T11:50:00", actualLocal: undefined },
    ]);
  });

  it("drops an excused verdict even though the segment still carries its minutes", () => {
    const day = {
      issueFlags: MissingCheckOut,
      segments: [{ index: 0, lateMinutes: 19, flags: Late | MissingCheckOut, expectedEndLocal: "2026-10-17T18:30:00" }],
    } as DayDto;
    expect(dayIssues(day).map((issue) => issue.kind)).toEqual(["missingCheckOut"]);
  });

  it("lists only the shift mismatch, since the other verdicts are suspended", () => {
    const day = { issueFlags: ShiftMismatch | Late | Absent, lateMinutes: 30, absentMinutes: 240 } as DayDto;
    expect(dayIssues(day).map((issue) => issue.kind)).toEqual(["shiftMismatch"]);
  });

  it("falls back to the day totals when no segment explains the flag", () => {
    const day = { issueFlags: Late | Absent, lateMinutes: 10, absentMinutes: 480, segments: [] } as DayDto;
    expect(dayIssues(day)).toEqual([
      { kind: "late", flag: Late, minutes: 10 },
      { kind: "absent", flag: Absent, minutes: 480 },
    ]);
  });
});

describe("workFigureState", () => {
  it.each([
    [{ issueFlags: 0, totalWorkMinutes: 480 }, "counted"],
    [{ issueFlags: Late, totalWorkMinutes: 470 }, "counted"],
    [{ issueFlags: MissingCheckIn | MissingCheckOut, totalWorkMinutes: 480 }, "countedDespiteMissing"],
    [{ issueFlags: MissingCheckOut, totalWorkMinutes: 0 }, "unknown"],
  ] as const)("%o → %s", (day, expected) => {
    expect(workFigureState(day as DayDto)).toBe(expected);
  });
});
