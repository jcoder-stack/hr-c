import type { JcStackAttendanceOvertimeMachineOvertimeMachineDayDto as MachineDay } from "@/api/models";
import { describe, expect, it } from "vitest";
import {
  daySeverity,
  isRestMachineOvertime,
  machineBadge,
  machineDayText,
  machineFigures,
  machineIssueDates,
  machinePunchesText,
  matchesDayFocus,
} from "./-day-calendar";

describe("daySeverity", () => {
  it("按缺卡 > 迟到 > 请假 > 休息 > 未核算 > 正常的优先级取严重度", () => {
    const cases: [string, Parameters<typeof daySeverity>[0], string][] = [
      ["缺卡位算 issue", { issueFlags: 8, calculated: true }, "issue"],
      ["班次与打卡不符算 issue", { issueFlags: 32, calculated: true }, "issue"],
      ["迟到分钟算 warning", { lateMinutes: 12, calculated: true }, "warning"],
      ["既迟到又请假时取 warning", { lateMinutes: 12, leaveMinutes: 240, calculated: true }, "warning"],
      ["请假分钟算 leave", { leaveMinutes: 240, calculated: true }, "leave"],
      ["休息日算 rest", { kind: 1, calculated: true }, "rest"],
      ["工作日未核算算 pending", { kind: 0, calculated: false }, "pending"],
      ["核算过且无异常算 ok", { kind: 0, calculated: true, totalWorkMinutes: 480 }, "ok"],
    ];
    for (const [label, day, expected] of cases) expect(daySeverity(day), label).toBe(expected);
  });
});

describe("matchesDayFocus", () => {
  it("按那一项自己的数判，不按严重度：既迟到又请假的天两项都算", () => {
    const lateWithLeave: Parameters<typeof matchesDayFocus>[0] = { lateMinutes: 8, leaveMinutes: 240, issueFlags: 1 };
    expect(matchesDayFocus(lateWithLeave, "late")).toBe(true);
    expect(matchesDayFocus(lateWithLeave, "leave")).toBe(true);
    expect(matchesDayFocus(lateWithLeave, "early")).toBe(false);
    expect(matchesDayFocus(lateWithLeave, "missing")).toBe(false);
  });

  it("缺卡只认两种缺卡位，旷工与班次不符不算", () => {
    expect(matchesDayFocus({ issueFlags: 4 }, "missing")).toBe(true);
    expect(matchesDayFocus({ issueFlags: 8 }, "missing")).toBe(true);
    expect(matchesDayFocus({ issueFlags: 16 }, "missing")).toBe(false);
    expect(matchesDayFocus({ issueFlags: 32 }, "missing")).toBe(false);
  });
});

const TEXTS: Record<string, string> = {
  "App::OvertimeMachine:DayLine": "弹性时长 {0}，{1}",
  "App::OvertimeMachine:BothDurations": "有效时长1 {0}、有效时长2 {1}",
  "App::OvertimeMachine:LunchDeducted": "扣午休 {0}",
  "App::OvertimeMachine:CellLine": "弹性时长 {0}",
  "App::OvertimeMachine:DayBadge": "弹性卡 {0}",
  "App::OvertimeMachine:DayBadgeIssue": "弹性卡异常",
  "App::OvertimeMachine:PunchesLine": "弹性卡 {0}",
  "App::ListSeparator": "、",
  "App::NextDay": "次日",
  "App::UnitHour": "小时",
  "App::UnitMinute": "分",
  "App::OvertimeMachineIssue:SinglePunchOnRestDay": "非工作日只有一张卡",
  "App::OvertimeMachineIssue:NoRule": "考勤组没有规则",
};
const L = (key: string, ...args: unknown[]) =>
  (TEXTS[key] ?? key).replace(/\{(\d+)\}/g, (_m, i) => String(args[Number(i)]));

describe("machineDayText", () => {
  const worked: MachineDay = { date: "2026-11-05", isWorkday: true, startTime: "2026-11-05T19:00", endTime: "2026-11-05T21:05", minutes: 125, thresholdMinutes: 125, issue: 0 };

  it("有弹性卡的日子写起止与时长", () => {
    expect(machineDayText(worked, L)).toBe("弹性时长 19:00–21:05，有效时长1 2 小时 5 分、有效时长2 2 小时 5 分");
  });

  it("没过门槛的天有效时长1 写 0 分，扣了午休的写扣多少", () => {
    expect(machineDayText({ ...worked, endTime: "2026-11-05T19:30", minutes: 30, thresholdMinutes: 0 }, L)).toBe(
      "弹性时长 19:00–19:30，有效时长1 0 分、有效时长2 30 分",
    );
    expect(machineDayText({ ...worked, lunchMinutes: 90 }, L)).toContain("、扣午休 1 小时 30 分");
  });

  it("末卡在次日凌晨时带次日", () => {
    const night: MachineDay = { ...worked, endTime: "2026-11-06T00:39", minutes: 339, thresholdMinutes: 339 };
    expect(machineDayText(night, L)).toBe("弹性时长 19:00–次日 00:39，有效时长1 5 小时 39 分、有效时长2 5 小时 39 分");
  });

  it("有异常的日子写原因而不是时长", () => {
    const single: MachineDay = { date: "2026-11-07", isWorkday: false, minutes: 0, issue: 4 };
    expect(machineDayText(single, L)).toBe("弹性时长 非工作日只有一张卡");
  });

  it.each<[string, MachineDay]>([
    ["组没有规则不算异常，也不显示", { date: "2026-11-05", minutes: 0, issue: 2 }],
    ["没有卡也没有异常", { date: "2026-11-05", minutes: 0, issue: 0 }],
  ])("%s", (_name, day) => {
    expect(machineDayText(day, L)).toBeNull();
  });
});

it.each<[string, MachineDay | undefined, string | null]>([
  ["全部卡，次日凌晨的带次日", { date: "2026-11-05", punches: ["2026-11-05T18:36", "2026-11-06T00:39"] }, "弹性卡 18:36、次日 00:39"],
  ["没有规则的天照写", { date: "2026-11-05", issue: 2, punches: ["2026-11-05T18:36"] }, "弹性卡 18:36"],
  ["没有卡不写", { date: "2026-11-05", punches: [] }, null],
  ["当天没有数据不写", undefined, null],
])("格子里的弹性卡：%s", (_name, day, expected) => {
  expect(machinePunchesText(day, L)).toBe(expected);
});

describe("machineBadge", () => {
  it.each<[string, MachineDay | undefined, ReturnType<typeof machineBadge>]>([
    ["有分钟写精确时长，不取整", { minutes: 85, issue: 0 }, { text: "弹性卡 1h25m", tone: "info" }],
    ["有异常留提醒角标", { minutes: 0, issue: 4 }, { text: "弹性卡异常", tone: "warning" }],
    ["没有规则的组不挂", { minutes: 0, issue: 2 }, null],
    ["没有分钟也没有异常不挂", { minutes: 0, issue: 0 }, null],
    ["当天没有卡不挂", undefined, null],
  ])("%s", (_name, day, expected) => {
    expect(machineBadge(day, L)).toEqual(expected);
  });
});

it.each<[string, MachineDay | undefined, Parameters<typeof isRestMachineOvertime>[1], boolean]>([
  ["休息日有分钟", { minutes: 30 }, "rest", true],
  ["休息日没有分钟", { minutes: 0, issue: 4 }, "rest", false],
  ["工作日有分钟只挂角标", { minutes: 30 }, "ok", false],
  ["没有卡", undefined, "rest", false],
])("休息日加班底色：%s", (_name, day, severity, expected) => {
  expect(isRestMachineOvertime(day, severity)).toBe(expected);
});

describe("machineFigures", () => {
  it("按日期的星期几分，不看排班是不是工作日；没有分钟的天不计天数", () => {
    expect(
      machineFigures([
        { date: "2026-11-05", isWorkday: true, minutes: 125, thresholdMinutes: 125 },
        { date: "2026-11-06", isWorkday: false, minutes: 60, thresholdMinutes: 0 },
        { date: "2026-11-07", isWorkday: true, minutes: 30, thresholdMinutes: 30 },
        { date: "2026-11-08", isWorkday: false, minutes: 275, thresholdMinutes: 275 },
        { date: "2026-11-09", minutes: 0, issue: 5 },
      ]),
    ).toEqual({
      valid1: { totalMinutes: 430, weekdayMinutes: 125, weekdayDays: 1, weekendMinutes: 305, weekendDays: 2 },
      valid2: { totalMinutes: 490, weekdayMinutes: 185, weekdayDays: 2, weekendMinutes: 305, weekendDays: 2 },
    });
  });

  it("没有加班分钟时不出这一格", () => {
    expect(machineFigures([{ date: "2026-11-07", minutes: 0, issue: 4 }])).toBeNull();
  });
});

it("没算出来的天按原因归拢，正常的天不列", () => {
  expect(
    machineIssueDates([
      { date: "2026-11-09", minutes: 0, issue: 5 },
      { date: "2026-11-05", minutes: 125, issue: 0 },
      { date: "2026-11-07", minutes: 0, issue: 4 },
      { date: "2026-11-03", minutes: 0, issue: 5 },
    ]),
  ).toEqual([
    { issue: 4, dates: ["2026-11-07"] },
    { issue: 5, dates: ["2026-11-03", "2026-11-09"] },
  ]);
});
