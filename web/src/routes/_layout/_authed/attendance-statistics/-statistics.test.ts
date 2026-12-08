import { describe, expect, it } from "vitest";
import { dayLines, parseLateLine, periodState, pickDefaultPeriod, sortRows } from "@/routes/_layout/_authed/attendance-statistics/-statistics";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

describe("期间状态", () => {
  const closed = { code: "2026-09", selected: true, isClosed: true, summarizedAtUtc: "2026-10-01" };
  const open = { code: "2026-10", selected: true, isClosed: false, summarizedAtUtc: "2026-11-01", unreviewedEmployees: 37, unreviewedDays: 52 };

  it.each([
    [[closed], { kind: "formal" }],
    [[closed, open], { kind: "estimate", employees: 37, days: 52, asOf: null }],
    [[closed, { ...open, asOf: "2026-11-19" }], { kind: "estimate", employees: 37, days: 52, asOf: "2026-11-19" }],
    [[closed, { ...open, summarizedAtUtc: null }], { kind: "missing", codes: ["2026-10"] }],
    [[{ ...open, selected: false }, closed], { kind: "formal" }],
  ])("所选月份 %j → %j（没选进的月份不影响）", (months, expected) => {
    expect(periodState(months)).toEqual(expected);
  });
});

describe("人员排行排序", () => {
  const rows = [
    { name: "乙", lateCount: 3, rate: 0.9 },
    { name: "甲", lateCount: 3, rate: null },
    { name: "丙", lateCount: 5, rate: 0.95 },
  ];

  it.each([
    ["lateCount desc", ["丙", "甲", "乙"]],
    ["rate", ["乙", "丙", "甲"]],
    ["rate desc", ["丙", "乙", "甲"]],
  ])("%s 同值按姓名、没有出勤率的排最后", (sorting, expected) => {
    expect(sortRows(rows, sorting, "lateCount desc").map((r) => r.name)).toEqual(expected);
  });
});

it.each([
  ["", null],
  ["0", null],
  ["3", 3],
  ["3.5", null],
  ["abc", null],
])("标出迟到 ≥ %j 次 → %j（空即不标）", (text, expected) => {
  expect(parseLateLine(text)).toBe(expected);
});

it("逐天异常：原始有、最终没有的另列一行标成已不算，纠正抵掉的注明纠正", () => {
  const lines = dayLines([
    { date: "2026-10-09", issueFlags: ISSUE_FLAG.Late, rawFigures: { issueFlags: ISSUE_FLAG.Late } },
    { date: "2026-10-10", issueFlags: 0, rawFigures: { issueFlags: ISSUE_FLAG.MissingCheckIn }, correctionId: "c1" },
    { date: "2026-10-11", issueFlags: ISSUE_FLAG.EarlyLeave, rawFigures: { issueFlags: ISSUE_FLAG.EarlyLeave | ISSUE_FLAG.Late } },
    { date: "2026-10-12", issueFlags: 0 },
  ]);
  expect(lines.map((l) => [l.date, l.keys.length, l.excused, l.corrected])).toEqual([
    ["2026-10-09", 1, false, false],
    ["2026-10-10", 1, true, true],
    ["2026-10-11", 1, false, false],
    ["2026-10-11", 1, true, false],
  ]);
});

it.each([
  ["2026-11-20", "2026-10"],
  ["2026-12-01", "2026-11"],
  ["2026-10-15", "2026-11"],
])("今天 %s 默认看 %s：最近一个已结束的周期，都没结束时取最新", (today, expected) => {
  const periods = [
    { code: "2026-11", dateTo: "2026-11-30T00:00:00" },
    { code: "2026-10", dateTo: "2026-10-31T00:00:00" },
  ];
  expect(pickDefaultPeriod(periods, today)?.code).toBe(expected);
});
