import { describe, expect, it } from "vitest";
import type {
  JcStackAttendanceSettlementFrontlineDayDto as Day,
  JcStackAttendanceSettlementFrontlinePersonDto as Person,
  JcStackAttendanceSettlementOvertimeReviewDto as OvertimeRow,
} from "@/api/models";
import {
  adjacentPending,
  calendarLines,
  overtimeEndGap,
  clerkLeaveUnmatched,
  datesBetween,
  groupDayRows,
  pageUnits,
  leaveSlipMissing,
  neighbours,
  personCalendar,
  overtimeGapMinutes,
  overtimeGapTotals,
  regularGapTotal,
  majorityBasis,
  overtimeChoices,
  monthOdd,
  tabTile,
  regularCause,
  leaveCause,
  overtimeOddOne,
  punchSpanMinutes,
  regularGapUnexplained,
  systemFacts,
  tabRows,
  REGULAR_ISSUES,
  LEAVE_ISSUES,
} from "@/routes/_layout/_authed/periods/$code/frontline/-workbench";
import { DAY_ISSUE, DECISION, type DayRow } from "@/routes/_layout/_authed/reconcile/-frontline";

const person = (days: Day[]): Person => ({ employeeId: "e1", name: "a", source: "s", days });

describe("leaveSlipMissing", () => {
  it.each([
    [DAY_ISSUE.LeaveDuration, [], true],
    [DAY_ISSUE.PersonalLeave, [{ minutes: 0 }], true],
    [DAY_ISSUE.LeaveDuration, [{ minutes: 240 }], false],
    [DAY_ISSUE.Hours, [], false],
  ])("差异 %i、系统假 %o → %s", (issues, ourLeaves, missing) => {
    expect(leaveSlipMissing({ issues: issues as Day["issues"], ourLeaves })).toBe(missing);
  });
});

describe("tabRows", () => {
  it("正班、假勤标签只列带各自差异的天，没差异只是选过的天不进", () => {
    const p = person([
      { date: "2026-10-01", issues: DAY_ISSUE.Hours as Day["issues"] },
      { date: "2026-10-02", issues: DAY_ISSUE.LeaveDuration as Day["issues"] },
      { date: "2026-10-03", issues: (DAY_ISSUE.Hours | DAY_ISSUE.LeaveDuration) as Day["issues"] },
      { date: "2026-10-04", issues: 0, decision: DECISION.KeepSystem },
    ]);
    expect(tabRows([p], REGULAR_ISSUES).map((r) => r.day.date)).toEqual(["2026-10-01", "2026-10-03"]);
    expect(tabRows([p], LEAVE_ISSUES).map((r) => r.day.date)).toEqual(["2026-10-02", "2026-10-03"]);
  });
});

describe("personCalendar", () => {
  const dates = datesBetween("2026-10-01", "2026-10-05");
  const days: Day[] = [
    { date: "2026-10-01", issues: DAY_ISSUE.Hours as Day["issues"], theirHours: 8, ourHours: 6 },
    { date: "2026-10-02", issues: 0, decision: DECISION.KeepSystem, theirHours: 8, ourHours: 8 },
    { date: "2026-10-03", issues: 0, theirHours: 8, ourHours: 8, ourOvertimeCounted: true, ourOvertimeHours: 2, theirEffectiveOvertime: 2 },
  ];
  const overtime: OvertimeRow[] = [
    { date: "2026-10-03T00:00:00", pending: false, confirmed: true, effectiveMinutes: 90 },
    { date: "2026-10-04T00:00:00", pending: true, confirmed: false, effectiveMinutes: 0, clerkMinutes: 120 },
  ];
  const cells = personCalendar(dates, [person(days)], overtime);

  it("格子状态：对账待处理或加班待核为待处理，处理过为已处理，有数据没差异为一致，什么都没有为空", () => {
    expect(cells.map((c) => c.state)).toEqual(["pending", "decided", "agree", "pending", "none"]);
  });

  it("加班系统一侧优先取加班核对的计入分钟，没有核对行时取对账里计入的打卡加班", () => {
    expect(cells[2].overtime).toEqual({ clerk: 2, system: 1.5 });
    expect(cells[0].overtime.system).toBeUndefined();
  });

  it("加班核对没取到时不当成一致：加班一行不明，已知的正班差异照样待处理", () => {
    const unknown = personCalendar(dates, [person(days)], undefined);
    expect(unknown.map((c) => c.lines.overtime.state)).toEqual(dates.map(() => "unknown"));
    expect(unknown.map((c) => c.state)).toEqual(["pending", "unknown", "unknown", "unknown", "unknown"]);
    expect(unknown[2].overtime.system).toBeUndefined();
  });

  it("待核日前后跳转只在待处理的格子之间", () => {
    expect(adjacentPending(cells, "2026-10-01")).toEqual({ prev: undefined, next: "2026-10-04" });
    expect(adjacentPending(cells, "2026-10-04")).toEqual({ prev: "2026-10-01", next: undefined });
  });
});

describe("neighbours", () => {
  it("按列表顺序取前后一人，不在列表里时都没有", () => {
    const list = [{ employeeId: "a" }, { employeeId: "b" }, { employeeId: "c" }];
    expect(neighbours(list, "b")).toEqual({ prev: { employeeId: "a" }, next: { employeeId: "c" } });
    expect(neighbours(list, "a").prev).toBeUndefined();
    expect(neighbours(list, "x")).toEqual({});
  });
});

describe("groupDayRows", () => {
  const row = (employeeId: string, name: string, date: string, state: DayRow["state"]): DayRow =>
    ({ id: `${employeeId}|${date}`, employeeId, name, source: "s", day: { date }, state }) as DayRow;

  it("puts people with more pending days first and each person's days in date order", () => {
    const rows = groupDayRows([
      row("a", "甲", "2026-10-02", "pending"),
      row("b", "乙", "2026-10-05", "pending"),
      row("a", "甲", "2026-10-01", "useClerk"),
      row("b", "乙", "2026-10-03", "pending"),
    ]);
    expect(rows.map((r) => (r.group ? `${r.employeeId}:${r.group.count}/${r.group.pending}` : r.day.date))).toEqual([
      "b:2/2",
      "2026-10-03",
      "2026-10-05",
      "a:2/1",
      "2026-10-01",
      "2026-10-02",
    ]);
  });
});

describe("pageUnits", () => {
  it("keeps a person's head row and days in one page unit", () => {
    const rows = [{ group: 1 }, {}, {}, { group: 1 }, {}];
    expect(pageUnits(rows).map((u) => u.length)).toEqual([3, 2]);
  });

  it("pages row by row when nothing is grouped", () => {
    expect(pageUnits([{}, {}, {}]).map((u) => u.length)).toEqual([1, 1, 1]);
  });
});

describe("punchSpanMinutes", () => {
  it("is the minutes from the first to the last punch, and nothing with fewer than two punches", () => {
    expect(punchSpanMinutes("2026-10-18T08:51:00", "2026-10-18T17:32:00")).toBe(521);
    expect(punchSpanMinutes("2026-10-18T08:51:00", "2026-10-18T08:51:00")).toBeNull();
    expect(punchSpanMinutes("2026-10-18T08:51:00", null)).toBeNull();
  });
});

describe("systemFacts", () => {
  it("lists what the system recorded, and adds no-punch only to an absent day without punches", () => {
    expect(systemFacts({ ourDayKind: 0, ourLateMinutes: 6 })).toEqual([{ kind: "late", minutes: 6 }]);
    expect(systemFacts({ ourDayKind: 0, ourAbsentMinutes: 480, ourPunchCount: 0 }).map((f) => f.kind)).toEqual(["absent", "noPunch"]);
    expect(systemFacts({ ourDayKind: 0, ourAbsentMinutes: 240, ourPunchCount: 2 }).map((f) => f.kind)).toEqual(["absent"]);
    expect(systemFacts({ ourDayKind: 0, ourIssueFlags: 12 as never }).map((f) => f.kind)).toEqual(["missingCheckIn", "missingCheckOut"]);
    expect(systemFacts({ ourDayKind: 1 as never }).map((f) => f.kind)).toEqual(["offDay"]);
    expect(systemFacts({}).map((f) => f.kind)).toEqual(["noSchedule"]);
  });
});

describe("regularGapUnexplained", () => {
  const check = (day: Parameters<typeof systemFacts>[0]) => regularGapUnexplained(day, systemFacts(day));
  it.each([
    ["late minutes match the gap", { ourDayKind: 0, theirHours: 8, ourHours: 7.9, ourLateMinutes: 6 }, false],
    ["late minutes match within rounding", { ourDayKind: 0, theirHours: 8, ourHours: 7.9, ourLateMinutes: 4 }, false],
    ["late minutes far short of the gap", { ourDayKind: 0, theirHours: 8, ourHours: 6, ourLateMinutes: 6 }, true],
    ["a gap with nothing recorded", { ourDayKind: 0, theirHours: 8, ourHours: 7 }, true],
    ["a missing punch cannot be quantified", { ourDayKind: 0, theirHours: 8, ourHours: 3.8, ourIssueFlags: 8 }, false],
    ["leave fills the gap", { ourDayKind: 0, theirHours: 8, ourHours: 4, ourLeaves: [{ minutes: 240 }] }, false],
    ["no clerk figure, no gap", { ourDayKind: 0, theirHours: null, ourHours: 0, ourAbsentMinutes: 480 }, false],
    ["figures agree", { ourDayKind: 0, theirHours: 8, ourHours: 8 }, false],
  ])("%s", (_name, day, expected) => {
    expect(check(day as never)).toBe(expected);
  });
});

describe("overtimeGapMinutes", () => {
  it.each([
    ["request and clerk above punches", { clerkMinutes: 480, effectiveMinutes: 450, systemMinutes: 450, hasRequest: true, requestedMinutes: 480 }, 30],
    ["request above clerk and punches", { clerkMinutes: 120, effectiveMinutes: 120, systemMinutes: 120, hasRequest: true, requestedMinutes: 180 }, 60],
    ["no request and no clerk sheet", { clerkMinutes: null, effectiveMinutes: 120, systemMinutes: 120, hasRequest: false, requestedMinutes: 90 }, 0],
    // 没申请的天计入数暂记 0；差额要比打卡算出的 1.5，不是暂记的 0
    ["no request: clerk vs punches, not the provisional 0", { clerkMinutes: 120, effectiveMinutes: 0, systemMinutes: 90, hasRequest: false, requestedMinutes: null }, 30],
    ["three apart: widest spread", { clerkMinutes: 360, effectiveMinutes: 420, systemMinutes: 420, hasRequest: true, requestedMinutes: 480 }, 120],
  ])("%s", (_name, row, expected) => {
    expect(overtimeGapMinutes(row)).toBe(expected);
  });
});

describe("overtimeOddOne", () => {
  it.each([
    ["punches below clerk and request", { threeWay: 3, clerkMinutes: 480, systemMinutes: 450, hasRequest: true, requestedMinutes: 480 }, { source: "system", minutes: -30, majority: 480 }],
    ["request above the other two", { threeWay: 1, clerkMinutes: 120, systemMinutes: 120, hasRequest: true, requestedMinutes: 180 }, { source: "request", minutes: 60, majority: 120 }],
    ["clerk below the other two", { threeWay: 2, clerkMinutes: 60, systemMinutes: 120, hasRequest: true, requestedMinutes: 120 }, { source: "clerk", minutes: -60, majority: 120 }],
    ["no request: no odd one out", { threeWay: 5, clerkMinutes: 120, systemMinutes: 90, hasRequest: false, requestedMinutes: null }, null],
    ["all three apart", { threeWay: 4, clerkMinutes: 360, systemMinutes: 420, hasRequest: true, requestedMinutes: 480 }, null],
  ])("%s", (_name, row, expected) => {
    expect(overtimeOddOne(row as never)).toEqual(expected);
  });
});

describe("majorityBasis", () => {
  it.each([
    // 申请不同、文员不同：系统在多数里，照系统
    [1, 0],
    [2, 0],
    // 系统不同：文员与申请一样多，照文员
    [3, 3],
    // 各不相同、无申请、一致：没有多数可照
    [4, undefined],
    [5, undefined],
    [0, undefined],
  ])("three-way %i", (threeWay, expected) => {
    expect(majorityBasis(threeWay)).toBe(expected);
  });
});

describe("overtimeChoices", () => {
  it.each([
    // 同数的来源合成一个按钮，含系统的记系统
    ["clerk and system agree", { clerkMinutes: 150, hasRequest: true, requestedMinutes: 180, systemMinutes: 150 }, [[0, ["system", "clerk"], 150], [1, ["request"], 180]]],
    ["clerk and request agree", { clerkMinutes: 180, hasRequest: true, requestedMinutes: 180, systemMinutes: 90 }, [[0, ["system"], 90], [3, ["request", "clerk"], 180]]],
    // 比到 0.1 小时：121 与 120 分钟显示同为 2.0
    ["within a tenth of an hour", { clerkMinutes: 120, hasRequest: true, requestedMinutes: 121, systemMinutes: 90 }, [[0, ["system"], 90], [3, ["request", "clerk"], 121]]],
    ["no request, no clerk", { clerkMinutes: null, hasRequest: false, requestedMinutes: null, systemMinutes: 90 }, [[0, ["system"], 90]]],
  ])("%s", (_name, row, expected) => {
    expect(overtimeChoices(row as never).map((c) => [c.basis, c.sources, c.minutes])).toEqual(expected);
  });
});

describe("clerkLeaveUnmatched", () => {
  it.each([
    ["personal leave, no system leave", { theirMarks: 1, ourDayKind: 0, ourLeaves: [] }, true],
    ["personal leave covered by a system leave", { theirMarks: 1, ourDayKind: 0, ourLeaves: [{ leaveType: 0, minutes: 480 }] }, false],
    // 公假 ◇ 系统没有对应假别，节假日上记 ◇ 不算差异
    ["public leave on a holiday", { theirMarks: 4, ourDayKind: 2, ourLeaves: [] }, false],
    ["public leave on a workday", { theirMarks: 4, ourDayKind: 0, ourLeaves: [] }, false],
    ["compensatory leave on a rest day", { theirMarks: 2, ourDayKind: 1, ourLeaves: [] }, false],
    ["compensatory leave on a workday", { theirMarks: 2, ourDayKind: 0, ourLeaves: [] }, true],
    ["seniority leave on a rest day", { theirMarks: 16, ourDayKind: 1, ourLeaves: [] }, true],
  ])("%s", (_name, day, expected) => {
    expect(clerkLeaveUnmatched(day as never)).toBe(expected);
  });
});

describe("tabTile", () => {
  const row = (employeeId: string, issues: number, state: string) => ({ employeeId, state, day: { issues } }) as never;
  it("待处理的天与人、各原因的数（只数待处理）、定过的天", () => {
    const causeOf = (day: Day) => (((day.issues ?? 0) & DAY_ISSUE.Absent) !== 0 ? "absent" : "other");
    const tile = tabTile(
      [row("a", DAY_ISSUE.Hours, "pending"), row("a", DAY_ISSUE.Hours | DAY_ISSUE.Absent, "pending"), row("b", DAY_ISSUE.Absent, "keepSystem"), row("c", DAY_ISSUE.Hours, "settled")],
      causeOf,
      ["absent", "other", "missing"],
    );
    expect(tile).toEqual({ pendingDays: 2, people: 1, causes: [{ cause: "absent", count: 1 }, { cause: "other", count: 1 }], decided: 1, total: 3 });
  });
});

describe("regularCause", () => {
  const workday = { ourDayKind: 0, issues: DAY_ISSUE.Hours } as Day;
  it.each([
    ["没排班", { ourDayKind: undefined }, "offday"],
    ["休息日有卡", { ourDayKind: 1 }, "offday"],
    ["文员记了节假日", { issues: (DAY_ISSUE.Hours | DAY_ISSUE.Holiday) as Day["issues"] }, "offday"],
    ["一张卡没有的旷工", { ourAbsentMinutes: 480, ourPunchCount: 0 }, "absent"],
    ["有卡缺下班卡（缺卡也记了旷工）", { ourAbsentMinutes: 240, ourPunchCount: 1, ourIssueFlags: 8 as Day["ourIssueFlags"] }, "missing"],
    ["迟到", { ourLateMinutes: 41, ourPunchCount: 2 }, "late"],
    ["早退", { ourEarlyLeaveMinutes: 30, ourPunchCount: 2 }, "late"],
    ["有卡旷工（迟到超阈值折的）", { ourAbsentMinutes: 60, ourPunchCount: 2 }, "absent"],
    ["打卡满了、文员记少", { ourPunchCount: 2 }, "other"],
  ])("%s", (_, day, cause) => {
    expect(regularCause({ ...workday, ...day } as Day)).toBe(cause);
  });
});

describe("leaveCause", () => {
  const leave = [{ leaveType: 1, minutes: 240 }];
  it.each([
    ["文员有假、系统一条假都没有", { issues: DAY_ISSUE.LeaveDuration, ourLeaves: [] }, "noslip"],
    ["系统有假、文员没记", { issues: DAY_ISSUE.ClerkLeaveMissing, ourLeaves: leave }, "clerkmiss"],
    ["文员事假、系统是别的假", { issues: DAY_ISSUE.PersonalLeave | DAY_ISSUE.LeaveDuration, ourLeaves: leave }, "type"],
    ["只差时长", { issues: DAY_ISSUE.LeaveDuration, ourLeaves: leave }, "duration"],
  ])("%s", (_, day, cause) => {
    expect(leaveCause(day as Day)).toBe(cause);
  });
});

describe("monthOdd", () => {
  it.each([
    ["two sources agree", { system: 176, clerk: 176.04 }, undefined],
    ["two sources differ", { system: 172, clerk: 176 }, "system"],
    ["no clerk sheet", { system: 172, clerk: null }, undefined],
    ["clerk is the odd one", { system: 12.5, request: 12.5, clerk: 14 }, "clerk"],
    ["request is the odd one", { system: 12.5, request: 5, clerk: 12.5 }, "request"],
    ["system is the odd one", { system: 4.5, request: 5, clerk: 5 }, "system"],
    ["all three differ", { system: 1, request: 2, clerk: 3 }, "system"],
    ["no clerk, request differs", { system: 4, request: 5, clerk: null }, "system"],
  ])("%s", (_name, values, expected) => {
    expect(monthOdd(values)).toBe(expected);
  });
});

describe("人员行的差异合计", () => {
  it("正班：多和少分开加，定过的天与文员没写小时的天不算", () => {
    const row = (ourHours: number, theirHours: number | undefined, state = "pending") => ({ state, day: { ourHours, theirHours } });
    const rows = [row(7.94, 8), row(7.9, 8), row(6, 4), row(0, 8, "settled"), row(8, undefined)];
    expect(regularGapTotal(rows as never)).toEqual({ more: 2, less: 0.2 });
  });

  it("加班：系统比文员，没有文员数比申请；只有申请不同的天另计申请", () => {
    const row = (systemMinutes: number, clerkMinutes: number | null, requestedMinutes: number | null, threeWay: number, pending = true) =>
      ({ systemMinutes, clerkMinutes, requestedMinutes, hasRequest: requestedMinutes != null, threeWay, pending });
    const rows = [
      row(450, 480, 480, 3), // 系统不同
      row(120, 60, 120, 2), // 文员不同
      row(0, null, 480, 4), // 没有文员数
      row(60, null, null, 5), // 只有系统，没有可比的
      row(120, 120, 180, 1), // 申请不同
      row(0, 480, 480, 3, false), // 已定
    ];
    expect(overtimeGapTotals(rows as never)).toEqual({ system: { more: 1, less: 8.5 }, request: { more: 1, less: 0 } });
  });
});

describe("calendarLines", () => {
  const regularPending: Day = { date: "2026-10-01", issues: DAY_ISSUE.Hours as Day["issues"], theirHours: 8, ourHours: 6 };
  const regularDecided: Day = { ...regularPending, decision: DECISION.UseClerk };
  const leaveDay = (ourMinutes: number, marks: number): Day => ({
    date: "2026-10-01",
    issues: DAY_ISSUE.LeaveDuration as Day["issues"],
    theirMarks: marks as Day["theirMarks"],
    ourLeaves: ourMinutes ? [{ minutes: ourMinutes }] : [],
  });

  it("只有差的那一行上色：正班差、加班请假不差时加班请假仍是一致", () => {
    const lines = calendarLines(regularPending, undefined, 0);
    expect([lines.regular.state, lines.overtime.state, lines.leave.state]).toEqual(["pending", "same", "same"]);
    expect(calendarLines(regularDecided, undefined, 0).regular.state).toBe("decided");
  });

  it.each([
    ["文员记了事假、系统没有假单", 0, 1, "slipMissing"],
    ["系统有假单、文员没记", 240, 0, "clerkMissing"],
    ["两边都有、时长或假别不同", 240, 1, "differs"],
  ])("请假：%s", (_name, ourMinutes, marks, kind) => {
    expect(calendarLines(leaveDay(ourMinutes, marks), undefined, ourMinutes).leave).toEqual({ state: "pending", kind });
  });

  it("加班按三方分类：一方不同写那一方的数与另两方；已定的天标已定", () => {
    const row = { pending: true, threeWay: 3, clerkMinutes: 480, systemMinutes: 450, hasRequest: true, requestedMinutes: 480 };
    expect(calendarLines(undefined, row as never, 0).overtime).toEqual({ state: "pending", kind: "odd", odd: "system", oddMinutes: 450, majority: 480 });
    expect(calendarLines(undefined, { ...row, pending: false, confirmed: true, basis: 3 } as never, 0).overtime.state).toBe("decided");
    expect(calendarLines(undefined, { pending: true, threeWay: 4 } as never, 0).overtime.kind).toBe("allDiffer");
  });
});

describe("overtimeEndGap", () => {
  const base = { hasRequest: true, date: "2026-10-05T00:00:00", requestedStartTime: "18:00:00", requestedEndTime: "20:00:00" };
  it.each([
    ["早于申请结束是早走（负）", { lastPunchLocal: "2026-10-05T19:46:00" }, -14],
    ["晚于申请结束是超出（正），不设阈值", { lastPunchLocal: "2026-10-05T20:05:00" }, 5],
    ["跨日申请按次日比", { requestedStartTime: "22:00:00", requestedEndTime: "02:00:00", lastPunchLocal: "2026-10-06T01:30:00" }, -30],
    ["带天数的结束时刻", { requestedStartTime: "22:00:00", requestedEndTime: "1.02:00:00", lastPunchLocal: "2026-10-06T02:10:00" }, 10],
    ["没有申请为空", { hasRequest: false, lastPunchLocal: "2026-10-05T19:46:00" }, null],
    ["没有卡为空", { lastPunchLocal: null }, null],
  ])("%s", (_name, patch, expected) => {
    expect(overtimeEndGap({ ...base, ...patch } as never)).toBe(expected);
  });
});
