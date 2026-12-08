import { describe, expect, it } from "vitest";
import { toValues } from "@/routes/_layout/_authed/attendance-settings/-settings-form";
import {
  changedSettings,
  effectsOf,
  isPenaltyLadderOn,
  isRuleOn,
  type SettingKey,
} from "@/routes/_layout/_authed/attendance-settings/-settings-layout";

const blank = () => toValues({});

describe("isRuleOn", () => {
  it.each([
    [true, true],
    [false, false],
    [["1"], true],
    [[], false],
    [3, true],
    [0, true],
    [null, false],
  ] as const)("%j → %s", (value, expected) => {
    expect(isRuleOn(value as never)).toBe(expected);
  });
});

describe("isPenaltyLadderOn", () => {
  it.each([
    [60, 0.5, true],
    [60, null, false],
    [null, 0.5, false],
  ])("门槛 %s、天数 %s → %s", (threshold, days, expected) => {
    const values = {
      ...blank(),
      hrReportLateEarlyPenaltyThresholdMinutes: threshold,
      hrReportLateEarlyPenaltyDays: days,
    };
    expect(isPenaltyLadderOn(values)).toBe(expected);
  });
});

describe("changedSettings", () => {
  it("多选只换了先后次序不算改动", () => {
    const saved = { ...blank(), saturdayOvertimePayTypes: ["1", "2"] };
    const values = { ...saved, saturdayOvertimePayTypes: ["2", "1"] };
    expect(changedSettings(values, saved)).toEqual([]);
  });

  it("两边都是清空的必填数字不算改动，改了值才算", () => {
    const saved = blank();
    expect(changedSettings({ ...saved }, saved)).toEqual([]);
    expect(changedSettings({ ...saved, periodStartDay: 5, exemptHireDate: true }, saved)).toEqual([
      "periodStartDay",
      "exemptHireDate",
    ]);
  });
});

describe("effectsOf", () => {
  it.each<[SettingKey[], string[]]>([
    [["periodStartDay"], []],
    [["scheduleWindowToleranceHours"], ["recalc"]],
    [["saturdayOvertimePayTypes", "leaveTypesCountedAsAttendancePiece"], ["recalc", "summarize"]],
    [["hrReportLateEarlyPenaltyDays"], ["export"]],
  ])("%j → %j", (keys, expected) => {
    expect(effectsOf(keys)).toEqual(expected);
  });
});
