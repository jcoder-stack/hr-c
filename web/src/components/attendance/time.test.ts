import { describe, expect, it } from "vitest";
import { formatHours, formatInstant, todayIso, zonedMidnightUtc } from "./time";

describe("formatInstant", () => {
  it("按传入的时区显示，与测试进程的纽约时区无关", () => {
    const cases: [string, string | null | undefined, string, string][] = [
      ["空值归一成空串", null, "Asia/Shanghai", ""],
      ["非法值原样返回，便于发现脏数据", "not-a-date", "Asia/Shanghai", "not-a-date"],
      ["按租户时区", "2026-08-17T01:05:00Z", "Asia/Shanghai", "2026-08-17 09:05"],
      ["跨日落到次日", "2026-08-16T16:30:00Z", "Asia/Shanghai", "2026-08-17 00:30"],
      ["午夜显示 00:00 而不是 24:00", "2026-08-16T16:00:00Z", "Asia/Shanghai", "2026-08-17 00:00"],
      ["不带时区后缀按 UTC 解析", "2026-08-17T01:05:00", "Asia/Shanghai", "2026-08-17 09:05"],
      ["运行时不认的时区名按 UTC", "2026-08-17T01:05:00Z", "Not/AZone", "2026-08-17 01:05"],
    ];
    for (const [label, value, zone, expected] of cases) {
      expect(formatInstant(value, zone), label).toBe(expected);
    }
  });
});

describe("todayIso", () => {
  const now = new Date("2026-09-29T16:30:00Z");

  it("按传入时区的日历取今天", () => {
    expect(todayIso("Asia/Shanghai", now)).toBe("2026-09-30");
    expect(todayIso("America/New_York", now)).toBe("2026-09-29");
  });
});

describe("zonedMidnightUtc", () => {
  it("取该时区当天 0 点，夏令时切换与 0 点被跳过的日子都对", () => {
    const cases: [string, string, string, string][] = [
      ["东八区是前一日 UTC 16:00", "2026-10-02", "Asia/Shanghai", "2026-10-01T16:00:00.000Z"],
      ["纽约夏令时开始当天 0 点仍是 EST", "2026-03-08", "America/New_York", "2026-03-08T05:00:00.000Z"],
      ["次日 0 点已是 EDT", "2026-03-09", "America/New_York", "2026-03-09T04:00:00.000Z"],
      ["夏令时结束当天 0 点仍是 EDT", "2026-11-01", "America/New_York", "2026-11-01T04:00:00.000Z"],
      ["0 点被跳过取跳变后的 01:00", "2026-09-06", "America/Santiago", "2026-09-06T04:00:00.000Z"],
      ["0 点被跳过取跳变后的 01:00", "2026-03-08", "America/Havana", "2026-03-08T05:00:00.000Z"],
    ];
    for (const [label, date, zone, expected] of cases) {
      expect(new Date(zonedMidnightUtc(date, zone)).toISOString(), label).toBe(expected);
    }
  });
});

// 口径按 0.1 小时向上取整后分钟是 6 的倍数，显示要和企微单据上的小时数一致
describe("formatHours", () => {
  it.each([
    [252, "4.2 h"],
    [250, "4.17 h"],
    [60, "1 h"],
    [30, "0.5 h"],
    [-90, "-1.5 h"],
    [0, "—"],
    [null, "—"],
  ])("%s minutes → %s", (minutes, expected) => {
    expect(formatHours(minutes, "h")).toBe(expected);
  });
});
