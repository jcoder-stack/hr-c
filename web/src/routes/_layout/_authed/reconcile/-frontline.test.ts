import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementFrontlineDayDto as Day } from "@/api/models";
import {
  DAY_ISSUE,
  DAY_ISSUE_KEYS,
  differingTotals,
  LEAVE_TOTAL_KEY,
  WORK_HOURS_TOTAL_KEY,
  totalPair,
  DECISION,
  dayRows,
  dayState,
  clerkUnavailableKey,
  countByPendingDays,
  decisionItems,
  filterPeople,
  parseExcludedDates,
  pendingDayRows,
  personGrid,
  COMPARE_ITEM,
  DEFAULT_COMPARE_ITEMS,
  readCompareItems,
  writeCompareItems,
  withDecisions,
  withinDates,
} from "@/routes/_layout/_authed/reconcile/-frontline";

const day = (date: string, over: Partial<Day> = {}): Day => ({
  date,
  issues: DAY_ISSUE.Hours,
  decision: DECISION.None,
  decisionStale: false,
  canUseClerk: true,
  theirText: "8",
  theirHours: 8,
  theirMarks: 0,
  ...over,
});

describe("dayState", () => {
  it.each([
    [day("2026-09-05"), "pending"],
    [day("2026-09-05", { decision: DECISION.KeepSystem }), "keepSystem"],
    // 文员表改过：以系统为准的回到待处理
    [day("2026-09-05", { decision: DECISION.KeepSystem, decisionStale: true }), "pending"],
    [day("2026-09-05", { decision: DECISION.UseClerk, issues: 0 }), "useClerk"],
    [day("2026-09-05", { decision: DECISION.UseClerk, issues: 0, decisionStale: true }), "pending"],
  ] as const)("%o is %s", (d, expected) => {
    expect(dayState(d)).toBe(expected);
  });
});

describe("decisionItems", () => {
  it("skips rows already decided the same way and cells that cannot be taken as is", () => {
    const rows = dayRows([
      {
        employeeId: "e1",
        name: "A",
        source: "f·s",
        days: [
          day("2026-09-05", { theirOvertimeHours: 2 }),
          day("2026-09-12", { decision: DECISION.UseClerk }),
          day("2026-09-19", { canUseClerk: false, theirText: "◎", theirHours: null }),
        ],
      },
    ]);

    const clerk = decisionItems(rows, DECISION.UseClerk);
    expect(clerk.items.map((i) => i.date)).toEqual(["2026-09-05"]);
    expect(clerk.skipped).toBe(2);
    // 只有套用不了的那一天算「不能以文员为准」，已经选过的不算
    expect(clerk.unavailable).toBe(1);

    // 两种选择都带文员的加班行
    expect(clerk.items[0].overtime).toBe(2);
    expect(decisionItems(rows, DECISION.KeepSystem).items.map((i) => i.overtime)).toEqual([2, 0, 0]);

    const system = decisionItems(rows, DECISION.KeepSystem);
    expect(system.items.map((i) => i.date)).toEqual(["2026-09-05", "2026-09-12", "2026-09-19"]);
  });
});

describe("withDecisions", () => {
  it("updates the chosen days and recounts pending days", () => {
    const result = withDecisions(
      { people: [{ employeeId: "e1", days: [day("2026-09-05"), day("2026-09-06")], pendingDays: 2 }] },
      [{ employeeId: "e1", date: "2026-09-05" }],
      DECISION.KeepSystem,
    );
    expect(result.people?.[0].pendingDays).toBe(1);
    expect(result.people?.[0].days?.[0].decision).toBe(DECISION.KeepSystem);
  });
});

describe("dayRows and personGrid", () => {
  const people = [
    {
      employeeId: "e1",
      name: "张三",
      source: "仓储·9月",
      days: [
        day("2026-09-01", { issues: 0 }),
        day("2026-09-02"),
        day("2026-09-03", { issues: 0, decision: DECISION.UseClerk }),
      ],
    },
    { employeeId: "e2", name: "李四", source: "装配·9月", days: [day("2026-09-01", { issues: 0 })] },
  ];

  it("lists only differing or decided days in the daily table", () => {
    expect(dayRows(people).map((r) => r.day.date)).toEqual(["2026-09-02", "2026-09-03"]);
  });

  it.each([
    [{ pendingOnly: true }, ["e1"]],
    [{ pendingOnly: false }, ["e1", "e2"]],
    [{ pendingOnly: false, source: "装配·9月" }, ["e2"]],
    [{ pendingOnly: false, name: "张" }, ["e1"]],
  ])("filters people by %o", (filter, expected) => {
    const grid = personGrid(people, filter);
    expect(grid.rows.map((r) => r.person.employeeId)).toEqual(expected);
    expect(grid.dates).toEqual(
      ["2026-09-01", "2026-09-02", "2026-09-03"].filter((d) => grid.rows.some((r) => r.cells.has(d))),
    );
  });
});

describe("pendingDayRows", () => {
  it("takes only pending days of the chosen people and leaves live choices alone", () => {
    const people = [
      {
        employeeId: "e1",
        source: "仓储·9月",
        days: [
          day("2026-09-01"),
          day("2026-09-02", { decision: DECISION.KeepSystem }),
          day("2026-09-03", { decision: DECISION.UseClerk, decisionStale: true }),
          day("2026-09-04", { issues: 0 }),
          day("2026-09-05", { issues: 0, decision: DECISION.KeepSystem, decisionStale: true }),
        ],
      },
      { employeeId: "e2", source: "装配·9月", days: [day("2026-09-01")] },
    ];
    expect(pendingDayRows(people).map((r) => `${r.employeeId} ${r.day.date}`)).toEqual([
      "e1 2026-09-01",
      "e1 2026-09-03",
      "e2 2026-09-01",
    ]);
  });
});

describe("filterPeople", () => {
  const people = [
    { employeeId: "e1", department: "智造中心/生产交付部/产品B生产部", attendanceGroup: "考勤组1" },
    { employeeId: "e2", department: "研发中心/工艺部/一车间", attendanceGroup: "考勤组6" },
  ];
  it.each([
    [{ department: "", group: "" }, ["e1", "e2"]],
    // 部门路径里任一段都能搜到
    [{ department: "工艺部", group: "" }, ["e2"]],
    [{ department: "", group: "考勤组1" }, ["e1"]],
    [{ department: "研发", group: "考勤组1" }, []],
  ])("%o", (filter, expected) => {
    expect(filterPeople(people, filter).map((p) => p.employeeId)).toEqual(expected);
  });
});

describe("clerkUnavailableKey", () => {
  it("returns undefined when the clerk can be used", () => {
    expect(clerkUnavailableKey({ canUseClerk: true, clerkUnavailable: 0 })).toBeUndefined();
  });

  it.each([1, 2, 3, 4, 5, 6])("maps reason %i to a message key", (reason) => {
    expect(clerkUnavailableKey({ canUseClerk: false, clerkUnavailable: reason as never })).toBeTruthy();
  });
});

describe("compare items", () => {
  it("defaults to hours, overtime and leave duration when nothing valid is stored", () => {
    expect(DEFAULT_COMPARE_ITEMS).toBe(COMPARE_ITEM.RegularHours | COMPARE_ITEM.Overtime | COMPARE_ITEM.LeaveDuration);
    expect(readCompareItems({ getItem: () => null })).toBe(DEFAULT_COMPARE_ITEMS);
    expect(readCompareItems({ getItem: () => "abc" })).toBe(DEFAULT_COMPARE_ITEMS);
    expect(
      readCompareItems({
        getItem: () => {
          throw new Error("blocked");
        },
      }),
    ).toBe(DEFAULT_COMPARE_ITEMS);
  });

  it("round-trips a chosen set, drops unknown bits and tolerates write failure", () => {
    const store = new Map<string, string>();
    writeCompareItems(COMPARE_ITEM.RegularHours | COMPARE_ITEM.Absent | 1024, { setItem: (k, v) => void store.set(k, v) });
    expect(readCompareItems({ getItem: (k) => store.get(k) ?? null })).toBe(COMPARE_ITEM.RegularHours | COMPARE_ITEM.Absent);
    writeCompareItems(0, { setItem: (k, v) => void store.set(k, v) });
    expect(readCompareItems({ getItem: (k) => store.get(k) ?? null })).toBe(0);
    expect(() =>
      writeCompareItems(1, {
        setItem: () => {
          throw new Error("full");
        },
      }),
    ).not.toThrow();
  });

  it("labels the overtime-not-adopted reason", () => {
    expect(clerkUnavailableKey(day("2026-09-06", { canUseClerk: false, clerkUnavailable: 7 }))).toBe(
      "App::Frontline:ClerkUnavailableOvertimeIgnored",
    );
  });

  it("labels the leave-duration issue", () => {
    expect(DAY_ISSUE_KEYS.find(([bit]) => bit === 64)?.[1]).toBe("App::Frontline:IssueLeaveDuration");
  });
});

describe("differingTotals", () => {
  it("lists ignored totals only when the numbers differ, and flags them", () => {
    const list = differingTotals([
      { key: "病假", theirs: 0, ours: 0, agree: true, ignored: true },
      { key: "加班总时长", theirs: 2, ours: 0, agree: false, ignored: true },
      { key: "正班", theirs: 8, ours: 7, agree: false },
      { key: "事假", theirs: 1, ours: 1, agree: true },
      // 不忽略假别时请假总时长只供请假合计列显示，各假别已经在比，不再列一遍
      { key: "请假总时长", theirs: 3, ours: 1, agree: true, ignored: true },
    ]);
    expect(list.map((i) => [i.total.key, i.ignored])).toEqual([
      ["加班总时长", true],
      ["正班", false],
    ]);
  });
});

describe("totalPair", () => {
  it("formats clerk / system with one decimal and flags a difference", () => {
    const totals = [
      { key: "加班总时长", theirs: 1, ours: 1, agree: true },
      { key: "正班总时长", theirs: 168, ours: 151.54, agree: false },
    ];
    expect(totalPair(totals, WORK_HOURS_TOTAL_KEY)).toEqual({ text: "168 / 151.5", agree: false });
    expect(totalPair([{ key: "正班总时长", theirs: 8, ours: 8.04, agree: true }], WORK_HOURS_TOTAL_KEY)?.agree).toBe(true);
    expect(totalPair([], WORK_HOURS_TOTAL_KEY)).toBeUndefined();
  });

  it("shows the clerk's own text when a leave column is not a number", () => {
    const totals = [{ key: "请假总时长", theirs: null, theirText: "3 + 半天", ours: 8, agree: false, ignored: true }];
    expect(totalPair(totals, LEAVE_TOTAL_KEY)).toEqual({ text: "3 + 半天 / 8", agree: false });
  });
});

describe("date filter", () => {
  const people = [
    {
      employeeId: "a",
      source: "s",
      pendingDays: 3,
      days: [day("2026-10-05"), day("2026-10-06"), day("2026-10-08"), day("2026-10-09", { issues: 0 })],
    },
    {
      employeeId: "b",
      source: "s",
      pendingDays: 1,
      days: [day("2026-10-06"), day("2026-10-09", { issues: 0 })],
    },
    { employeeId: "manual", source: "s", pendingDays: 0, days: [] },
  ];

  it("keeps only days inside the range and not excluded, and recounts pending days", () => {
    const kept = withinDates(people, {
      from: "2026-10-06",
      to: "2026-10-09",
      excluded: new Set(["2026-10-06"]),
    });
    expect(kept[0].days?.map((d) => d.date)).toEqual(["2026-10-08", "2026-10-09"]);
    expect(kept.map((p) => p.pendingDays)).toEqual([1, 0, 0]);
    expect(pendingDayRows(kept).map((r) => r.id)).toEqual(["a|s|2026-10-08"]);
  });

  it("returns the same people when nothing is filtered", () => {
    expect(withinDates(people, { excluded: new Set() })).toBe(people);
  });

  it("counts people by pending days left in view and skips people without daily data", () => {
    expect(countByPendingDays(people, { excluded: new Set() })).toEqual({
      agree: 0,
      differ: 2,
    });
    expect(
      countByPendingDays(people, {
        excluded: new Set(["2026-10-05", "2026-10-06"]),
      }),
    ).toEqual({
      agree: 1,
      differ: 1,
    });
  });

  it("drops malformed and repeated excluded dates from the address bar", () => {
    expect(parseExcludedDates("2026-10-07,x,2026-10-05,2026-10-07,")).toEqual(["2026-10-05", "2026-10-07"]);
    expect(parseExcludedDates(undefined)).toEqual([]);
  });
});
