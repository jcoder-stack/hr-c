import { describe, expect, it } from "vitest";
import {
  ALL_DEPARTMENTS,
  cellIs,
  cellSource,
  cellSourceKey,
  dateRange,
  employeeSummary,
  indexRoster,
  type RosterCell,
  shiftsInView,
  twoWeekWindow,
  rosterQuery,
  rosterStats,
} from "./-roster";
import { toRosterShift } from "./-roster-shift";

describe("indexRoster", () => {
  it("按员工与日期把日排班和员工自己的覆盖并到同一格", () => {
    const idx = indexRoster({
      employees: [{ id: "e1", name: "x" }],
      days: [
        {
          id: "d1",
          employeeId: "e1",
          date: "2026-09-07",
          kind: 1,
          shiftId: null,
          decidedBy: 0,
          windowStartUtc: "",
          windowEndUtc: "",
          assignmentSource: 0,
          version: 1,
        },
      ],
      overrides: [{ id: "o1", scope: 0, targetId: "e1", date: "2026-09-07", kind: 1 }],
    });
    const cell = idx.get("e1")?.get("2026-09-07");
    expect(cell).toEqual({ kind: 1, shiftId: null, decidedBy: 0, overrideId: "o1" });
    expect(idx.get("e1")?.get("2026-09-08")).toBeUndefined();

    // 考勤组范围的覆盖不挂到员工格上，清除按钮只对员工自己的覆盖出现
    const groupScoped = indexRoster({
      employees: [{ id: "e1" }],
      days: [{ id: "d1", employeeId: "e1", date: "2026-09-07", kind: 0, decidedBy: 1 }],
      overrides: [{ id: "o1", scope: 1, targetId: "g1", date: "2026-09-07", kind: 1 }],
    });
    expect(groupScoped.get("e1")?.get("2026-09-07")?.overrideId).toBeNull();
  });
});

describe("date helpers", () => {
  it("从本周一起算两周，跨月按 UTC 进位，不受本地时区影响", () => {
    expect(twoWeekWindow("2026-09-10")).toEqual({ from: "2026-09-07", to: "2026-09-20" });
    expect(dateRange("2026-09-07", 3)).toEqual(["2026-09-07", "2026-09-08", "2026-09-09"]);
    expect(dateRange("2026-09-30", 2)).toEqual(["2026-09-30", "2026-10-01"]);
  });
});

describe("cellSource", () => {
  it("按 decidedBy 归类来源", () => {
    expect(cellSource({ kind: 0, shiftId: "s", decidedBy: 0, overrideId: "o" })).toBe("override");
    expect(cellSource({ kind: 1, shiftId: null, decidedBy: 1, overrideId: null })).toBe("override");
    expect(cellSource({ kind: 2, shiftId: null, decidedBy: 2, overrideId: null })).toBe("calendar");
    expect(cellSource({ kind: 0, shiftId: "s", decidedBy: 3, overrideId: null })).toBe("pattern");
    // 按打卡匹配是在规则说上班之后换班次，来源仍是规则
    for (const decidedBy of [4, 5, 6]) {
      expect(cellSource({ kind: 0, shiftId: "s", decidedBy, overrideId: null })).toBe("pattern");
    }
    expect(cellSource({ kind: null, shiftId: null, decidedBy: null, overrideId: null })).toBe(
      "none",
    );
  });
});

describe("cellSourceKey", () => {
  it("labels an override created by a clerk choice separately", () => {
    const base = { kind: 0, shiftId: null, decidedBy: 0 };
    expect(cellSourceKey({ ...base, overrideId: "o", fromClerk: true })).toBe("App::Roster:Source:Clerk");
    expect(cellSourceKey({ ...base, overrideId: "o" })).toBe("App::Roster:Source:Override");
  });
});

const work = (shiftId: string, decidedBy = 3): RosterCell => ({ kind: 0, shiftId, decidedBy, overrideId: null });

describe("cellIs", () => {
  it.each([
    ["今天及以后还没上班卡的天算待定", work("s", 6), "2026-11-20", true],
    ["过去没卡的天已按默认班次判，不算待定", work("s", 6), "2026-11-19", false],
    ["按打卡匹配到的天不是待定", work("s", 4), "2026-11-21", false],
  ])("%s", (_, cell, date, expected) => {
    expect(cellIs(cell, date, "2026-11-20", "pending")).toBe(expected);
  });

  it("考勤组覆盖也算人改过", () => {
    expect(cellIs({ kind: 1, shiftId: null, decidedBy: 1, overrideId: null }, "2026-11-20", "2026-11-20", "override")).toBe(
      true,
    );
  });
});

describe("shiftsInView", () => {
  it("按排的天数排序，待定的天不计入班次", () => {
    const row = new Map([
      ["2026-11-16", work("night")],
      ["2026-11-17", work("day")],
      ["2026-11-18", work("day")],
      ["2026-11-20", work("mid", 6)],
    ]);
    const result = shiftsInView(["e1"], new Map([["e1", row]]), [...row.keys()], "2026-11-20");
    expect(result).toEqual([
      { shiftId: "day", days: 2 },
      { shiftId: "night", days: 1 },
    ]);
  });
});

describe("employeeSummary", () => {
  it("上班不含待定，休息含节假日与调休，人改过另计", () => {
    const row = new Map<string, RosterCell>([
      ["2026-11-19", work("s")],
      ["2026-11-20", work("s", 6)],
      ["2026-11-21", { kind: 1, shiftId: null, decidedBy: 3, overrideId: null }],
      ["2026-11-22", { kind: 5, shiftId: null, decidedBy: 0, overrideId: "o" }],
    ]);
    expect(employeeSummary(row, [...row.keys(), "2026-11-23"], "2026-11-20")).toEqual({
      work: 1,
      rest: 2,
      override: 1,
      pending: 1,
    });
  });
});

describe("toRosterShift", () => {
  it("固定班取第一段上班时刻（按段序，不按数组序），弹性班只给到岗区间", () => {
    const fixed = toRosterShift({
      id: "n",
      type: 0,
      segments: [
        { index: 1, start: "1.04:00:00", end: "1.08:00:00" },
        { index: 0, start: "20:00:00", end: "1.02:00:00" },
      ],
    });
    expect([fixed.start, fixed.segments[0].end]).toEqual(["20:00", { time: "02:00", nextDay: true }]);
    const flex = toRosterShift({ id: "f", type: 1, flexInStart: "08:00:00", flexInEnd: "09:00:00" });
    expect([flex.start, flex.arrive]).toEqual([null, { start: "08:00", end: "09:00" }]);
  });
});

describe("rosterQuery", () => {
  it.each([
    ["d1", "", { DepartmentId: "d1", Filter: undefined }],
    ["d1", " 张 ", { DepartmentId: "d1", Filter: "张" }],
    [ALL_DEPARTMENTS, "emp06", { DepartmentId: undefined, Filter: "emp06" }],
    [ALL_DEPARTMENTS, "  ", null],
    ["", "张", null],
  ])("部门 %s、关键字 %j → %j", (department, keyword, expected) => {
    const query = rosterQuery(department, keyword, "2026-11-16", "2026-11-29");
    expect(query === null ? null : { DepartmentId: query.DepartmentId, Filter: query.Filter }).toEqual(expected);
  });
});

describe("离职后的日子", () => {
  it("标成不在职，不计入「还没生成」", () => {
    const idx = indexRoster({
      employees: [{ id: "e", name: "孙小军", inactiveDates: ["2026-11-20", "2026-11-21"] }],
      days: [{ employeeId: "e", date: "2026-11-19", kind: 0, shiftId: "s", decidedBy: 3 }],
    });
    const dates = ["2026-11-19", "2026-11-20", "2026-11-21", "2026-11-22"];
    expect(idx.get("e")?.get("2026-11-20")?.inactive).toBe(true);
    // 11-22 在职却没有排班行，仍是「还没生成」
    expect(rosterStats(["e"], idx, dates, "2026-11-27").notGenerated).toBe(1);
  });
});
