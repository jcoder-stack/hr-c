import { describe, expect, it } from "vitest";
import { leaveBreakdown } from "@/components/attendance/leave-breakdown";

describe("leaveBreakdown", () => {
  it.each([
    ["没有法定假也没有请假时不列", { publicHolidayDays: 0, leaveByType: [{ leaveType: 2, days: 0 }] }, []],
    [
      "法定假在前，假别按编号排，0 天的不列",
      {
        publicHolidayDays: 3,
        leaveByType: [
          { leaveType: 2, days: 1 },
          { leaveType: 0, days: 0 },
          { leaveType: 1, days: 0.5 },
        ],
      },
      [{ days: 3 }, { leaveType: 1, days: 0.5 }, { leaveType: 2, days: 1 }],
    ],
    ["没开法定假计入时只有假别", { leaveByType: [{ leaveType: 1, days: 2 }] }, [{ leaveType: 1, days: 2 }]],
  ] as const)("%s", (_name, summary, expected) => {
    expect(leaveBreakdown(summary as never)).toEqual(expected);
  });
});
