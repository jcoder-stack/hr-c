import type { Localize } from "@jcoder-stack/abp-react/react";
import { describe, expect, it } from "vitest";
import {
  createAttendanceGroupSchema,
  EMPTY_VALUES,
  emptyOvertimeRules,
  isOvertimeRoundingLegacy,
  OVERTIME_ROUNDING_CHOICES,
  overtimeRoundingFromMinutes,
  overtimeRoundingToMinutes,
  overtimeRulesConfigured,
  previewWeeks,
  type MatchShiftInfo,
  misroutedSegmentStarts,
  type OvertimeRuleValue,
  type ShiftMatchCandidateValue,
  shiftMatchIssues,
  uncoveredRanges,
  type WorkPatternValue,
} from "./-group-form";

const L = ((key: string) => key) as Localize;
const DAY = "day";
const NIGHT = "night";

const rotation: WorkPatternValue = {
  type: "3",
  shiftId: "",
  restDays: [0],
  altRestDays: [],
  sequence: [DAY, NIGHT],
  anchorDate: "2026-06-01",
  rotationWeeks: 2,
};

describe("previewWeeks for a rotation", () => {
  it("switches shift every N weeks, rests on rest days, rewinds before the anchor, empty until filled", () => {
    const rows = previewWeeks(rotation, "2026-06-01", 5);
    expect(rows.map((r) => r.days[0])).toEqual([DAY, DAY, NIGHT, NIGHT, DAY]); // 每周一
    expect(rows[2].days[6]).toBeNull(); // 6/21 周日
    expect(previewWeeks(rotation, "2026-05-25", 1)[0].days[0]).toBe(NIGHT);
    expect(previewWeeks({ ...rotation, anchorDate: "" }, "2026-06-01", 1)[0].days[0]).toBeNull();
    expect(previewWeeks({ ...rotation, rotationWeeks: Number.NaN }, "2026-06-01", 1)[0].days[0]).toBeNull();
  });
});

describe("createAttendanceGroupSchema for a rotation", () => {
  const schema = createAttendanceGroupSchema(L);
  const base = { ...EMPTY_VALUES, code: "R", name: "R", workPattern: rotation };
  const issues = (workPattern: WorkPatternValue) =>
    schema.safeParse({ ...base, workPattern }).error?.issues.map((i) => i.path.join(".")) ?? [];

  it("accepts a valid rotation; rejects repeating shifts and a non-Monday anchor", () => {
    expect(issues(rotation)).toEqual([]);
    const cases: [Partial<WorkPatternValue>, string][] = [
      [{ sequence: [DAY, DAY] }, "workPattern.sequence"],
      [{ anchorDate: "2026-06-02" }, "workPattern.anchorDate"],
    ];
    for (const [patch, path] of cases) expect(issues({ ...rotation, ...patch }), JSON.stringify(patch)).toContain(path);
  });
});

describe("overtime rules", () => {
  const schema = createAttendanceGroupSchema(L);
  const weekly: WorkPatternValue = { ...EMPTY_VALUES.workPattern, shiftId: DAY };
  const filled = (rule: OvertimeRuleValue): OvertimeRuleValue => ({
    ...rule,
    compensation: "1",
    multiplier: 2,
    roundingMinutes: "0",
    roundingMode: "",
  });
  const issues = (overtimeRules: OvertimeRuleValue[]) =>
    schema
      .safeParse({ ...EMPTY_VALUES, code: "G", name: "G", workPattern: weekly, overtimeRules })
      .error?.issues.map((i) => i.path.join(".")) ?? [];

  it("counts any filled cell (even a lone daily cap) as configured; blank rows mean no rule", () => {
    expect(overtimeRulesConfigured(emptyOvertimeRules())).toBe(false);
    const rules = emptyOvertimeRules();
    rules[2] = { ...rules[2], dailyCapMinutes: 240 };
    expect(overtimeRulesConfigured(rules)).toBe(true);
  });

  it("requires every row once any cell is filled; all blank or all complete (cap blank) passes", () => {
    expect(issues(emptyOvertimeRules())).toEqual([]);
    expect(issues(emptyOvertimeRules().map(filled))).toEqual([]);
    const rules = emptyOvertimeRules();
    rules[0] = filled(rules[0]);
    expect(issues(rules)).toEqual([
      "overtimeRules.1.compensation",
      "overtimeRules.1.multiplier",
      "overtimeRules.1.roundingMinutes",
      "overtimeRules.2.compensation",
      "overtimeRules.2.multiplier",
      "overtimeRules.2.roundingMinutes",
    ]);
  });

  it.each([
    ["0", "", []],
    ["60", "", ["overtimeRules.1.roundingMode"]],
    ["30", "", ["overtimeRules.1.roundingMode"]],
    ["6", "", ["overtimeRules.1.roundingMode"]],
    ["60", "1", []],
    ["30", "1", []],
    ["6", "2", []],
  ])("rounding choice %s with mode %j needs a mode only when it rounds", (roundingMinutes, roundingMode, expected) => {
    const rules = emptyOvertimeRules().map(filled);
    rules[1] = { ...rules[1], roundingMinutes, roundingMode };
    expect(issues(rules)).toEqual(expected);
  });

  // 容忍只配合向下取整（"2"），且大于 0、小于步长；留空总是合法
  it.each([
    ["60", "2", Number.NaN, []],
    ["60", "2", 5, []],
    ["60", "2", 59, []],
    ["60", "2", 60, ["overtimeRules.1.roundingToleranceMinutes"]],
    ["60", "2", 0, ["overtimeRules.1.roundingToleranceMinutes"]],
    ["60", "0", 5, ["overtimeRules.1.roundingToleranceMinutes"]],
    ["60", "1", 5, ["overtimeRules.1.roundingToleranceMinutes"]],
    ["0", "", 5, ["overtimeRules.1.roundingToleranceMinutes"]],
  ])("rounding %s mode %j tolerance %s", (roundingMinutes, roundingMode, roundingToleranceMinutes, expected) => {
    const rules = emptyOvertimeRules().map(filled);
    rules[1] = { ...rules[1], roundingMinutes, roundingMode, roundingToleranceMinutes };
    expect(issues(rules)).toEqual(expected);
  });

  it("maps precision choices to the backend step minutes and back", () => {
    expect(OVERTIME_ROUNDING_CHOICES.map((c) => [c.value, overtimeRoundingToMinutes(c.value)])).toEqual([
      ["0", 0],
      ["60", 60],
      ["30", 30],
      ["6", 6],
    ]);
    expect([0, 60, 30, 6].map((m) => overtimeRoundingFromMinutes(m))).toEqual(["0", "60", "30", "6"]);
    expect(overtimeRoundingFromMinutes(null)).toBe("");
    expect(isOvertimeRoundingLegacy("")).toBe(false);
    expect(["0", "60", "30", "6"].some(isOvertimeRoundingLegacy)).toBe(false);
  });

  it("flags a stored step outside the four choices until HR picks one", () => {
    expect(overtimeRoundingFromMinutes(45)).toBe("45");
    expect(isOvertimeRoundingLegacy("45")).toBe(true);
    const rules = emptyOvertimeRules().map(filled);
    rules[1] = { ...rules[1], roundingMinutes: "45", roundingMode: "1" };
    expect(issues(rules)).toEqual(["overtimeRules.1.roundingMinutes"]);
  });
});

describe("overtime switch", () => {
  const schema = createAttendanceGroupSchema(L);
  const weekly: WorkPatternValue = { ...EMPTY_VALUES.workPattern, shiftId: DAY };
  const issues = (overtimeEnabled: boolean, overtimeRules = emptyOvertimeRules()) =>
    schema
      .safeParse({ ...EMPTY_VALUES, code: "G", name: "G", workPattern: weekly, overtimeEnabled, overtimeRules })
      .error?.issues.map((i) => i.path.join(".")) ?? [];

  it("requires every rule row's compensation, multiplier and rounding once on; blank rules pass while off", () => {
    expect(issues(false)).toEqual([]);
    expect(issues(true)).toEqual([
      "overtimeRules.0.compensation",
      "overtimeRules.0.multiplier",
      "overtimeRules.0.roundingMinutes",
      "overtimeRules.1.compensation",
      "overtimeRules.1.multiplier",
      "overtimeRules.1.roundingMinutes",
      "overtimeRules.2.compensation",
      "overtimeRules.2.multiplier",
      "overtimeRules.2.roundingMinutes",
    ]);
  });
});

describe("previewWeeks", () => {
  it("alternates by the backend's parity, loops a cycle from (and before) the anchor, fills weekly non-rest days", () => {
    const pattern = (p: Partial<WorkPatternValue>): WorkPatternValue => ({
      type: "0",
      shiftId: "S",
      restDays: [],
      altRestDays: [],
      sequence: [],
      anchorDate: "",
      rotationWeeks: Number.NaN,
      ...p,
    });
    // 与库里 WC-BIGSMALL 一致：基准 2026-01-05 只休周日，交替周休周六周日；9 月 7 日那周距基准 35 周，应为双休
    const alt = previewWeeks(
      pattern({ type: "1", restDays: [0], altRestDays: [0, 6], anchorDate: "2026-01-05" }),
      "2026-09-07",
      2,
    );
    expect(alt[0].weekStart).toBe("2026-09-07");
    expect(alt[0].days).toEqual(["S", "S", "S", "S", "S", null, null]);
    expect(alt[1].days).toEqual(["S", "S", "S", "S", "S", "S", null]);

    const cycle = previewWeeks(
      pattern({ type: "2", shiftId: "", sequence: ["N", "N", "N", "N", "", ""], anchorDate: "2026-09-09" }),
      "2026-09-07",
      1,
    );
    expect(cycle[0].days).toEqual([null, null, "N", "N", "N", "N", null]);

    expect(previewWeeks(pattern({ restDays: [6, 0] }), "2026-09-07", 1)[0].days).toEqual([
      "S", "S", "S", "S", "S", null, null,
    ]);
  });
});

describe("createAttendanceGroupSchema", () => {
  it("周排要选班次，循环排班不要求班次；可空数值留空能通过", () => {
    const result = createAttendanceGroupSchema(L).safeParse({ ...EMPTY_VALUES, code: "G1", name: "标准组" });
    expect(result.error?.issues.map((issue) => issue.path.join("."))).toEqual(["workPattern.shiftId"]);

    const cycle = {
      ...EMPTY_VALUES,
      code: "G1",
      name: "循环",
      workPattern: { ...EMPTY_VALUES.workPattern, type: "2", shiftId: "", sequence: ["N", ""], anchorDate: "2026-09-09" },
    };
    expect(createAttendanceGroupSchema(L).safeParse(cycle).success).toBe(true);

    const blank = { ...EMPTY_VALUES, code: "G1", name: "标准组", workPattern: { ...EMPTY_VALUES.workPattern, shiftId: "S" } };
    expect(createAttendanceGroupSchema(L).safeParse(blank).success).toBe(true);
  });

  it("大小周的基准日不是周一时报错", () => {
    const result = createAttendanceGroupSchema(L).safeParse({
      ...EMPTY_VALUES,
      code: "G1",
      name: "大小周",
      workPattern: {
        type: "1",
        shiftId: "S",
        restDays: [0],
        altRestDays: [0, 6],
        sequence: [],
        anchorDate: "2026-01-06",
        rotationWeeks: Number.NaN,
      },
    });
    expect(result.error?.issues.map((i) => i.path.join("."))).toEqual(["workPattern.anchorDate"]);
  });
});

/** 「14:00」「次日 04:00」写成 "+04:00"。 */
function candidate(shiftId: string, start: string, end: string): ShiftMatchCandidateValue {
  const part = (value: string) => ({ time: value.replace("+", ""), nextDay: value.startsWith("+") });
  const s = part(start);
  const e = part(end);
  return { shiftId, start: s.time, startNextDay: s.nextDay, end: e.time, endNextDay: e.nextDay };
}

describe("uncoveredRanges", () => {
  it.each([
    ["白班 04–14、晚班 14–次日 04 覆盖整天", [candidate(DAY, "04:00", "14:00"), candidate(NIGHT, "14:00", "+04:00")], []],
    [
      "绕回来的空档挪回当天：05–14、14–次日 04 空出 04–05",
      [candidate(DAY, "05:00", "14:00"), candidate(NIGHT, "14:00", "+04:00")],
      [{ start: 240, end: 300 }],
    ],
    [
      "时段中间的空档",
      [candidate(DAY, "04:00", "12:00"), candidate(NIGHT, "14:00", "+04:00")],
      [{ start: 720, end: 840 }],
    ],
    ["有没填齐的行时不算", [candidate(DAY, "04:00", ""), candidate(NIGHT, "14:00", "+04:00")], []],
  ])("%s", (_label, candidates, expected) => {
    expect(uncoveredRanges(candidates)).toEqual(expected);
  });
});

describe("misroutedSegmentStarts", () => {
  // 白班 08:00–11:40、13:10–17:30；晚班 20:00–次日 02:00、次日 04:00–08:00
  const shifts = new Map<string, MatchShiftInfo>([
    [DAY, { id: DAY, name: "白班", segmentStarts: [480, 790] }],
    [NIGHT, { id: NIGHT, name: "晚班", segmentStarts: [1200, 1680] }],
  ]);

  it.each([
    ["分界在午休后上班之后，不提示", "14:00", []],
    ["分界早于 13:10，午休后的上班卡落进晚班时段", "13:00", [{ shiftId: DAY, segmentStart: 790, otherShiftId: NIGHT }]],
  ])("%s", (_label, boundary, expected) => {
    const candidates = [candidate(DAY, "04:00", boundary), candidate(NIGHT, boundary, "+04:00")];
    expect(misroutedSegmentStarts(candidates, shifts)).toEqual(expected);
  });

  it("晚班零点后那段的上班时刻落在自己的时段里，不提示", () => {
    const candidates = [candidate(DAY, "04:00", "14:00"), candidate(NIGHT, "14:00", "+05:00")];
    expect(misroutedSegmentStarts(candidates, shifts)).toEqual([]);
  });
});

describe("shiftMatchIssues", () => {
  const keys = (candidates: ShiftMatchCandidateValue[], patternShiftId = DAY) =>
    shiftMatchIssues({ enabled: true, candidates }, patternShiftId).map((issue) => issue.key);

  it.each([
    ["合法配置放行，时段之间可以有空档", [candidate(DAY, "05:00", "12:00"), candidate(NIGHT, "14:00", "+04:00")], []],
    ["只有一个候选", [candidate(DAY, "04:00", "14:00")], ["App::ShiftMatchTooFew"]],
    [
      "班次重复",
      [candidate(DAY, "04:00", "14:00"), candidate(DAY, "14:00", "+04:00")],
      ["App::ShiftMatchShiftDuplicate"],
    ],
    [
      "起点不早于终点",
      [candidate(DAY, "14:00", "04:00"), candidate(NIGHT, "14:00", "+04:00")],
      ["App::ShiftMatchWindowInvalid"],
    ],
    [
      "时段重叠",
      [candidate(DAY, "04:00", "15:00"), candidate(NIGHT, "14:00", "+04:00")],
      ["App::ShiftMatchOverlap"],
    ],
    [
      "跨度超过 24 小时",
      [candidate(DAY, "04:00", "14:00"), candidate(NIGHT, "14:00", "+05:00")],
      ["App::ShiftMatchSpanTooLong"],
    ],
  ])("%s", (_label, candidates, expected) => {
    expect(keys(candidates)).toEqual(expected);
  });

  it("上班班次不在候选里", () => {
    expect(keys([candidate(DAY, "04:00", "14:00"), candidate(NIGHT, "14:00", "+04:00")], "other")).toEqual([
      "App::ShiftMatchPatternShiftMissing",
    ]);
  });
});
