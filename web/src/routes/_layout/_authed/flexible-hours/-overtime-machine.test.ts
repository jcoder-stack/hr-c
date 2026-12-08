import { describe, expect, it } from "vitest";
import { compactDuration, dayKindKey, duration, hours, projectedHours, spanText, trendText } from "./-overtime-machine";

const UNITS = { hour: "小时", minute: "分" };

describe("加班打卡的时长与时刻", () => {
  it.each([
    [0, "0.00"],
    [125, "2.08"],
    [339, "5.65"],
  ])("小时只在显示时换算，两位小数：%i 分", (minutes, text) => {
    expect(hours(minutes)).toBe(text);
  });

  it.each([
    [0, "0 分"],
    [45, "45 分"],
    [60, "1 小时"],
    [125, "2 小时 5 分"],
  ])("时长写成小时与分：%i 分", (minutes, text) => {
    expect(duration(minutes, UNITS)).toBe(text);
  });

  it.each([
    [45, "45m"],
    [60, "1h"],
    [85, "1h25m"],
    [725, "12h5m"],
  ])("角标精确到分：%i 分", (minutes, text) => {
    expect(compactDuration(minutes)).toBe(text);
  });

  it.each([
    ["2026-11-05T19:00", "2026-11-05T21:05", "19:00–21:05"],
    ["2026-11-05T19:00", "2026-11-06T00:39", "19:00–次日 00:39"],
    ["2026-11-06T00:10", "2026-11-06T01:31", "次日 00:10–次日 01:31"],
  ])("归到当天的凌晨卡写次日：%s 至 %s", (start, end, text) => {
    expect(spanText(start, end, "2026-11-05", "次日")).toBe(text);
  });
});

it.each([
  ["工作日有时长", { isWorkday: true, issue: 0 }, "App::OvertimeMachine:Workday"],
  ["休息日", { isWorkday: false, issue: 0 }, "App::OvertimeMachine:RestDay"],
  ["工作日没有规则", { isWorkday: true, issue: 2 }, "App::OvertimeMachine:Workday"],
  ["没有排班不能说成非工作日", { isWorkday: false, issue: 1 }, undefined],
  ["不在职不能说成非工作日", { isWorkday: false, issue: 3 }, undefined],
] as const)("日子类别：%s", (_name, day, key) => {
  expect(dayKindKey(day)).toBe(key);
});

describe("达标趋势是推测，没推测时不能显示成达不到", () => {
  const LABELS = { reached: "预计达到", missed: "预计达不到" };

  it.each([
    [null, "—"],
    [undefined, "—"],
    [true, "预计达到"],
    [false, "预计达不到"],
  ] as const)("趋势 %s", (trend, text) => {
    expect(trendText(trend, LABELS)).toBe(text);
  });

  it.each([
    [null, "—"],
    [0, "0.00"],
    [1110, "18.50"],
  ] as const)("预计月底时长 %s 分", (minutes, text) => {
    expect(projectedHours(minutes)).toBe(text);
  });
});
