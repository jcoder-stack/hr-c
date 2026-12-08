import { describe, expect, it } from "vitest";
import { leafDepartments, scopeParams, stateParams, overtimeDiff, parseOvertimeHours, punchClock, requestSpan, timeOfDay, withGroupRows } from "@/routes/_layout/_authed/periods/$code/-overtime-review";

describe("parseOvertimeHours", () => {
  it.each([
    ["3.8", 228],
    ["2", 120],
    [" 0 ", 0],
    ["24", 1440],
    ["0.01", 1],
  ])("%s 小时计 %i 分钟", (text, minutes) => {
    expect(parseOvertimeHours(text)).toBe(minutes);
  });

  it.each(["", "-1", "24.1", "abc", "1,5"])("%s 不收", (text) => {
    expect(parseOvertimeHours(text)).toBeUndefined();
  });
});

describe("punchClock", () => {
  it.each([
    ["2026-10-08T20:02:00Z", "2026-10-08", { clock: "20:02", nextDay: false }],
    ["2026-10-19T06:01:00Z", "2026-10-18", { clock: "06:01", nextDay: true }],
    ["2026-11-01T08:05:00Z", "2026-10-31", { clock: "08:05", nextDay: true }],
    ["2026-10-17T19:40:00Z", "2026-10-18", { clock: "19:40", nextDay: false, monthDay: "10-17" }],
  ])("%s 归 %s：%o", (local, date, expected) => {
    expect(punchClock(local, date)).toEqual(expected);
  });

  it("没有卡为空", () => {
    expect(punchClock(null, "2026-10-08")).toBeUndefined();
  });
});

describe("requestSpan", () => {
  it.each([
    ["18:00:00", "20:00:00", false],
    ["18:00:00", "19:59:59.9710000", false],
    ["20:00:00", "1.08:00:00", true],
    ["22:00:00", "02:00:00", true],
  ])("%s–%s 跨日 %s", (start, end, nextDay) => {
    expect(requestSpan(start, end)?.nextDay).toBe(nextDay);
  });

  it("带天数的结束时刻只显示钟点", () => {
    expect(requestSpan("20:00:00", "1.08:00:00")).toEqual({ start: "20:00", end: "08:00", nextDay: true });
  });
});

describe("timeOfDay", () => {
  it.each([
    ["18:00:00", { clock: "18:00", nextDay: false }],
    ["1.06:00:00", { clock: "06:00", nextDay: true }],
  ])("%s → %o", (value, expected) => {
    expect(timeOfDay(value)).toEqual(expected);
  });
});

describe("leafDepartments", () => {
  it.each([
    ["制造中心/产品A车间/装配一组", "装配一组"],
    ["行政部", "行政部"],
    ["制造中心/一车间；品质部/检验组", "一车间；检验组"],
    ["制造中心/一车间；等 3 个", "一车间；等 3 个"],
    [null, ""],
  ])("%s → %s", (path, leaf) => {
    expect(leafDepartments(path)).toBe(leaf);
  });
});

describe("withGroupRows", () => {
  const head = (group: { employeeId: string }) => ({ employeeId: group.employeeId, date: "group" });

  it("每人的合计行插在这个人的天前面，人的顺序照合计", () => {
    const days = [
      { employeeId: "b", date: "10-01" },
      { employeeId: "a", date: "10-01" },
      { employeeId: "b", date: "10-02" },
    ];
    expect(withGroupRows(days, [{ employeeId: "b" }, { employeeId: "a" }], head).map((r) => `${r.employeeId}:${r.date}`)).toEqual([
      "b:group",
      "b:10-01",
      "b:10-02",
      "a:group",
      "a:10-01",
    ]);
  });

  it("不分组时原样返回", () => {
    const days = [{ employeeId: "a", date: "10-01" }];
    expect(withGroupRows(days, null, head)).toBe(days);
  });
});

describe("overtimeDiff", () => {
  it.each([
    [true, 120, 90, -30],
    [true, 120, 180, 60],
    [true, 120, null, -120],
    [false, null, 90, undefined],
  ])("有申请 %s、申请 %s、系统 %s → %s", (hasRequest, requested, system, diff) => {
    expect(overtimeDiff(hasRequest, requested, system)).toBe(diff);
  });
});

describe("stateParams", () => {
  it.each([
    ["pending", { Pending: true }],
    ["differs", { Confirmed: false, Comparison: 1 }],
    ["unrequested", { Confirmed: false, Comparison: 2 }],
    ["clerk", { ClerkMismatch: true }],
    ["agreed", { Agreed: true }],
    ["", {}],
  ])("%s → %o", (state, params) => {
    expect(stateParams(state)).toEqual(params);
  });
});

describe("scopeParams", () => {
  it.each([
    ["frontline", { Frontline: true }],
    ["0", { PayType: 0 }],
    ["3", { PayType: 3 }],
    ["", {}],
  ])("%s → %o", (scope, params) => {
    expect(scopeParams(scope)).toEqual(params);
  });
});
