import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import {
  dialogDiff,
  litDates,
  pendingAssignments,
  REST,
  restDatesIn,
  targetsOf,
  unscheduledDates,
} from "./-person-schedule";

const day = (date: string, label: 0 | 1 | null, issueFlags = 0): DayDto => ({
  date,
  issueFlags: issueFlags as DayDto["issueFlags"],
  actualShift: label === null ? undefined : { label },
});

describe("pendingAssignments", () => {
  it("同一天先后排两次，以后一次为准", () => {
    const pending = pendingAssignments([
      { dates: ["2026-07-01", "2026-07-02"], shift: "night" },
      { dates: ["2026-07-02"], shift: "day" },
    ]);
    expect(Object.fromEntries(pending)).toEqual({ "2026-07-01": "night", "2026-07-02": "day" });
  });
});

describe("targetsOf", () => {
  it("按班次归天，休息不带班次", () => {
    const targets = targetsOf("e", new Map([["2026-07-01", "night"], ["2026-07-05", REST], ["2026-07-02", "night"]]));
    expect(targets).toEqual([
      { employeeId: "e", dates: ["2026-07-01", "2026-07-02"], shiftId: "night" },
      { employeeId: "e", dates: ["2026-07-05"], shiftId: null },
    ]);
  });
});

describe("按记下的班次重判与选亮着的天", () => {
  // 排白班（段在当天结束）的工作日 / 休息日；label 是后端按实际打卡配出的日夜
  // 32 = 后端判了班次与打卡不符
  const workday = (date: string, label: 0 | 1, issueFlags = 0): DayDto => ({
    date,
    kind: 0,
    issueFlags: issueFlags as DayDto["issueFlags"],
    actualShift: { label },
    segments: [{ index: 0, plannedEndLocal: `${date}T17:30:00` }],
  });
  const night = workday("2026-07-01", 1, 32);
  const dayOk = workday("2026-07-20", 0);
  const restNight: DayDto = { date: "2026-07-12", kind: 1, actualShift: { label: 1 } };
  const crossesOf = (id: string) => (id === "N" ? true : id === "D" ? false : null);

  it.each([
    ["没记下：夜打卡排白班", undefined, "nightOnDayShift"],
    ["记下夜班", "N", null],
    ["记下日班仍不符", "D", "nightOnDayShift"],
    ["记下休息、这天有打卡", REST, "workedOnRest"],
    ["记下弹性班不预判", "F", null],
  ] as const)("dialogDiff %s", (_, pending, expected) => {
    expect(dialogDiff(night, pending, crossesOf)).toBe(expected);
  });

  it.each([
    ["加班过零点的工作日记下白班：不新增红框", "D", null],
    ["加班过零点的工作日记下休息：不新增红框", REST, null],
    ["没记下", undefined, null],
  ] as const)("dialogDiff 后端没判不符：%s", (_, pending, expected) => {
    expect(dialogDiff(workday("2026-07-02", 1), pending, crossesOf)).toBe(expected);
  });

  // 判了不符却说不出日夜：只有前一晚夜班尾卡、没有标签的天；标「日」而排的也是日班的天
  const tailOnly: DayDto = { ...workday("2026-07-03", 0, 32), actualShift: { unpaired: [] } };
  const dayLabelled = workday("2026-07-04", 0, 32);

  it.each([
    ["无标签：记下同一个日班，核算仍判不符", tailOnly, "D", "nightTailOnDayShift"],
    ["无标签：记下弹性班，不知道跨不跨零点", tailOnly, "F", "nightTailOnDayShift"],
    ["无标签：记下夜班才去掉红框", tailOnly, "N", null],
    ["标日排日：记下同一个日班，核算仍判不符", dayLabelled, "D", "shiftMismatch"],
    ["标日排日：记下夜班", dayLabelled, "N", "dayOnNightShift"],
  ] as const)("dialogDiff 说不出日夜的不符天：%s", (_, d, pending, expected) => {
    expect(dialogDiff(d, pending, crossesOf)).toBe(expected);
  });

  it.each([
    ["班次不符：只选名单里的天，名单外的休息日有打卡不选", [], ["2026-07-01"], ["2026-07-01"]],
    ["没排班有打卡：名单里的休息日照样选", [], ["2026-07-12"], ["2026-07-01", "2026-07-12"]],
    ["筛日班", ["day"], ["2026-07-01"], ["2026-07-20"]],
    ["筛夜班，名单外的休息日仍不选", ["night"], ["2026-07-01"], ["2026-07-01"]],
  ] as const)("litDates %s", (_, filter, listed, expected) => {
    const diffOf = (d: DayDto) => dialogDiff(d, undefined, crossesOf);
    expect(litDates([night, restNight, dayOk], new Set(filter), diffOf, new Set(listed))).toEqual(expected);
  });

  it("restDatesIn 只挑排班是休息的天", () => {
    expect(restDatesIn(["2026-07-01", "2026-07-12"], [night, restNight])).toEqual(["2026-07-12"]);
  });
});

describe("unscheduledDates", () => {
  it("没有排班行的异常日单独给出，弹窗要标出来而不是画成空格", () => {
    const days = [day("2026-07-05", null)];
    expect(unscheduledDates(days, ["2026-07-05", "2026-07-06T00:00:00"])).toEqual(["2026-07-06"]);
  });
});
