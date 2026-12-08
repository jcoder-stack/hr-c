import { describe, expect, it } from "vitest";
import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendancePolicyShiftDto as ShiftDto,
} from "@/api/models";
import { type DayShift, scheduleDiff, shiftCrossesMidnight } from "./-punch-shifts";

describe("scheduleDiff", () => {
  const day = (kind: NonNullable<DayDto["kind"]>, plannedEndLocal?: string, issueFlags = 0): DayDto => ({
    date: "2026-07-14",
    kind,
    issueFlags: issueFlags as DayDto["issueFlags"],
    segments: plannedEndLocal === undefined ? [] : [{ index: 0, plannedEndLocal }],
  });
  const shift = (label: DayShift["label"], unpaired: DayShift["unpaired"] = []): DayShift => ({
    label,
    span: null,
    unpaired,
  });

  it.each([
    ["后端判了班次不符：实际夜、排不跨零点的班", day(0, "2026-07-14T17:30:00", 32), "night", "nightOnDayShift"],
    ["后端判了班次不符：实际日、排跨零点的班", day(0, "2026-07-15T08:00:00", 32), "day", "dayOnNightShift"],
    ["按班上班、加班过零点：后端没判就不算不同", day(0, "2026-07-14T17:30:00"), "night", null],
    ["后端判了不符、当天无标签：下夜班排的日班", day(0, "2026-07-14T17:30:00", 32), null, "nightTailOnDayShift"],
    ["后端判了不符、标日且排白班：说不出日夜，给通用文案", day(0, "2026-07-14T17:30:00", 32), "day", "shiftMismatch"],
    ["休息日无标签无卡", day(1), null, null],
    ["休息日上了日班", day(1), "day", "workedOnRest"],
    ["法定假日上了夜班", day(2), "night", "workedOnRest"],
    ["公司假日上了班", day(3), "day", "workedOnRest"],
    ["调休上了班", day(4), "day", "workedOnRest"],
    ["实际没标", day(0, "2026-07-14T17:30:00"), null, null],
    ["实际日、排日班", day(0, "2026-07-14T17:30:00"), "day", null],
  ] as const)("%s", (_, input, label, expected) => {
    expect(scheduleDiff(input, shift(label))).toBe(expected);
  });

  it("休息日只有未配对卡也算上了班", () => {
    expect(scheduleDiff(day(1), shift(null, [{ atLocal: "2026-07-14T09:00:00", side: 0 }]))).toBe("workedOnRest");
  });

  it("当天未核算（没有段）时不判", () => {
    expect(scheduleDiff(day(0), shift("night"))).toBeNull();
  });
});

describe("shiftCrossesMidnight", () => {
  it.each([
    ["白班不跨", { type: 0, segments: [{ start: "08:00:00", end: "17:30:00" }] }, false],
    ["晚班下班在次日", { type: 0, segments: [{ start: "20:00:00", end: "1.08:00:00" }] }, true],
    ["弹性班不预判", { type: 1, segments: [] }, null],
    ["自由打卡不预判", { type: 2, segments: [] }, null],
  ] satisfies [string, Pick<ShiftDto, "type" | "segments">, boolean | null][])("%s", (_, shift, expected) => {
    expect(shiftCrossesMidnight(shift)).toBe(expected);
  });
});
