import { describe, expect, it } from "vitest";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";
import {
  cellKey,
  clusters,
  dayDistribution,
  FACT_KIND,
  lateBins,
  matching,
  orderFacts,
  peopleCount,
  repeats,
  reportDate,
  selectedMask,
  showReportColumn,
  TREND_TYPES,
  type TrendRow,
  toggleType,
  weeksOf,
} from "@/routes/_layout/_authed/periods/$code/-issue-trend";

const row = (employeeId: string, date: string, flags: number, over: Partial<TrendRow> = {}): TrendRow => ({
  employeeId,
  date,
  groupId: "g1",
  shiftId: "s1",
  flags,
  lateMinutes: 0,
  earlyMinutes: 0,
  absentMinutes: 0,
  ...over,
});
const LATE = TREND_TYPES[2];
const ABSENT = TREND_TYPES[0];
const ALL = TREND_TYPES.map((t) => t.key);

describe("异常分析人数", () => {
  it("同一人多天、一天多类只算一人；人次按一人一天", () => {
    const rows = [
      row("a", "2026-10-06", ISSUE_FLAG.Late | ISSUE_FLAG.EarlyLeave),
      row("a", "2026-10-08", ISSUE_FLAG.MissingCheckIn | ISSUE_FLAG.MissingCheckOut),
      row("b", "2026-10-08", ISSUE_FLAG.Absent),
    ];
    expect(peopleCount(rows, selectedMask(ALL))).toBe(2);
    expect(matching(rows, selectedMask(ALL))).toHaveLength(3);
    expect(peopleCount(rows, selectedMask(["missing"]))).toBe(1);
  });

  it("类型筛选至少留一类", () => {
    expect(toggleType(["late"], "late")).toEqual(["late"]);
    expect(toggleType(["late"], "absent")).toEqual(["absent", "late"]);
  });
});

describe("集中的异常", () => {
  const rows = [
    ...["a", "b", "c"].map((e) => row(e, "2026-10-06", ISSUE_FLAG.Late)),
    ...["d", "e"].map((e) => row(e, "2026-10-06", ISSUE_FLAG.Late, { shiftId: "s2" })),
    row("f", "2026-10-07", ISSUE_FLAG.Late),
  ];
  const scheduled = new Map([
    [cellKey("2026-10-06", "g1", "s1"), 100],
    [cellKey("2026-10-06", "g1", "s2"), 4],
  ]);

  it("按班次分开、一个人不算集中，可按人数或占比排", () => {
    expect(clusters(rows, scheduled, ALL, "people").map((c) => [c.shiftId, c.employeeIds.length])).toEqual([["s1", 3], ["s2", 2]]);
    expect(clusters(rows, scheduled, ALL, "share").map((c) => [c.shiftId, c.share])).toEqual([["s2", 0.5], ["s1", 0.03]]);
  });

  it("没选的类型不列，取不到应出勤人数时占比留空", () => {
    expect(clusters(rows, scheduled, ["absent"], "people")).toEqual([]);
    expect(clusters(rows, new Map(), ["late"], "people")[0].share).toBeNull();
  });

  it("这些人全月的异常天数分布", () => {
    const month = [...rows, row("a", "2026-10-08", ISSUE_FLAG.Late), row("a", "2026-10-09", ISSUE_FLAG.Absent)];
    expect(dayDistribution(month, ["a", "b", "c"], selectedMask(["late"]))).toEqual([[1, 2], [2, 1]]);
  });
});

describe("反复异常的人", () => {
  it("按类型分开数，2 天及以上才列，可能没登记的人不列", () => {
    const rows = [
      row("a", "2026-10-06", ISSUE_FLAG.Late, { lateMinutes: 3 }),
      row("a", "2026-10-08", ISSUE_FLAG.Late, { lateMinutes: 9 }),
      row("b", "2026-10-06", ISSUE_FLAG.Late),
      row("b", "2026-10-08", ISSUE_FLAG.Absent),
      ...["2026-10-06", "2026-10-08"].map((d) => row("silent", d, ISSUE_FLAG.Absent)),
    ];
    expect(repeats(rows, LATE, new Set())).toMatchObject([{ employeeId: "a", total: 12, max: 9 }]);
    expect(repeats(rows, ABSENT, new Set(["silent"]))).toEqual([]);
  });

  it("迟到分档含上界，超过 30 分钟并一档", () => {
    const bins = lateBins([5, 6, 30, 31].map((m, i) => row(`e${i}`, "2026-10-06", ISSUE_FLAG.Late, { lateMinutes: m })));
    expect(bins.map((b) => b.count)).toEqual([1, 1, 0, 0, 0, 1, 1]);
  });

  it("按周一到周日分组", () => {
    expect(weeksOf(["2026-10-03", "2026-10-04", "2026-10-05", "2026-10-06"])).toEqual([
      ["2026-10-03", "2026-10-04"],
      ["2026-10-05", "2026-10-06"],
    ]);
  });
});

describe("企微日报", () => {
  it("有人日报缺失才有这一列", () => {
    expect(showReportColumn([{ weComReportMissing: false }, {}])).toBe(false);
    expect(showReportColumn([{ weComReportMissing: false }, { weComReportMissing: true }])).toBe(true);
  });

  it.each([
    ["2026-11-09", "2026-11-01", "2026-11-30", "11-09"],
    ["2026-10-20", "2026-11-01", "2026-11-30", "10-20"],
    ["2025-12-20", "2026-01-01", "2026-01-31", "2025-12-20"],
    // 周期自己跨年时，只有月日看不出是哪一年
    ["2026-12-28", "2026-12-26", "2027-01-25", "2026-12-28"],
  ])("%s，周期 %s～%s", (date, from, to, text) => {
    expect(reportDate(date, from, to)).toBe(text);
  });

  it("日报缺失排在当天已知的事最前，其余次序不变", () => {
    const facts = [{ kind: FACT_KIND.NoRequest }, { kind: FACT_KIND.MakeupWorkday }, { kind: FACT_KIND.WeComNoRecord }];
    expect(orderFacts(facts).map((f) => f.kind)).toEqual([FACT_KIND.WeComNoRecord, FACT_KIND.NoRequest, FACT_KIND.MakeupWorkday]);
  });
});
