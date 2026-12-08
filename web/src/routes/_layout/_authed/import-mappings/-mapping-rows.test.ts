import { describe, expect, it } from "vitest";
import { EMPTY_MAPPING_ROW, toLeaveTypeMap } from "./-mapping-rows";

describe("toLeaveTypeMap", () => {
  it("只填原文不选假别的行报出来不静默丢弃，原文为空的行丢弃，原文去首尾空白作键", () => {
    const result = toLeaveTypeMap([
      { text: " 事假 ", leaveType: "2" },
      { ...EMPTY_MAPPING_ROW, text: "调休假" },
      EMPTY_MAPPING_ROW,
      { text: "  ", leaveType: "1" },
    ]);
    expect(result.missingLeaveType).toEqual([1]);
    expect(result.map).toEqual({ 事假: 2 });
  });
});
