import { describe, expect, it } from "vitest";
import { EMPTY_VERSION_VALUES } from "@/components/attendance/policy-version";
import { createShiftSchema, shiftWorkSpan, toOvertimeStartFields, toOvertimeStartSpan } from "./-shift-form";

describe("shiftWorkSpan", () => {
  it("扣掉落在班段内的休息，不重复扣段间休息，读得懂跨零点，弹性班按工时加休息，自由打卡没有时段", () => {
    const cases: [string, Parameters<typeof shiftWorkSpan>[0], { net: number; span: number } | null][] = [
      [
        "扣掉落在班段内的休息",
        { type: 0, segments: [{ index: 0, start: "08:00:00", end: "17:30:00" }], lunchStart: "12:00:00", lunchEnd: "13:30:00" },
        { net: 480, span: 570 },
      ],
      [
        "班内休息从所在的段里扣，未填齐的不扣",
        {
          type: 0,
          segments: [
            { index: 0, start: "08:00:00", end: "11:40:00" },
            { index: 1, start: "13:00:00", end: "17:40:00" },
          ],
          restBreaks: [
            { start: "10:00:00", end: "10:10:00" },
            { start: "15:30:00", end: "15:40:00" },
            { start: "16:00:00", end: "" },
          ],
        },
        { net: 480, span: 580 },
      ],
      ["没扣休息时两个数字相同", { type: 0, segments: [{ index: 0, start: "08:00:00", end: "17:30:00" }] }, { net: 570, span: 570 }],
      [
        "休息落在段与段之间时不重复扣",
        {
          type: 0,
          segments: [
            { index: 0, start: "08:00:00", end: "11:40:00" },
            { index: 1, start: "13:10:00", end: "17:30:00" },
          ],
          lunchStart: "11:40:00",
          lunchEnd: "13:10:00",
        },
        { net: 480, span: 570 },
      ],
      [
        "跨零点的班段",
        {
          type: 0,
          segments: [
            { index: 0, start: "20:00:00", end: "1.02:00:00" },
            { index: 1, start: "1.04:00:00", end: "1.08:00:00" },
          ],
        },
        { net: 600, span: 720 },
      ],
      [
        "弹性班的在岗跨度是工时加休息，与到岗窗口宽度无关",
        { type: 1, workDurationMinutes: 480, lunchStart: "12:00:00", lunchEnd: "13:30:00" },
        { net: 480, span: 570 },
      ],
      ["自由打卡班没有班次时段", { type: 2 }, null],
    ];
    for (const [label, shift, expected] of cases) expect(shiftWorkSpan(shift), label).toEqual(expected);
  });
});

describe("createShiftSchema", () => {
  const schema = createShiftSchema(((key: string) => key) as never);
  const flexible = {
    code: "FLEX",
    name: "弹性班",
    type: "1",
    colorIndex: 0,
    lateToleranceMinutes: 0,
    earlyLeaveToleranceMinutes: 0,
    requiredPunchCount: "2",
    flexInStart: "08:30",
    flexInEnd: "09:30",
    workDurationMinutes: 480,
    lunchStart: "",
    lunchEnd: "",
    overtimeStartTime: "",
    overtimeStartTimeNextDay: false,
    punchWindowStart: "",
    punchWindowEnd: "",
    punchWindowEndNextDay: false,
    segments: [],
    restBreaks: [],
    ...EMPTY_VERSION_VALUES,
  };
  const issues = (values: unknown) =>
    schema.safeParse(values).error?.issues.map((issue) => [issue.path.join("."), issue.message]);

  it("容忍填 0 表示不容忍可以保存，留空时拦下", () => {
    expect(schema.safeParse(flexible).success).toBe(true);
    expect(
      issues({ ...flexible, lateToleranceMinutes: Number.NaN, earlyLeaveToleranceMinutes: Number.NaN }),
    ).toEqual([
      ["lateToleranceMinutes", "App::ToleranceRequired"],
      ["earlyLeaveToleranceMinutes", "App::ToleranceRequired"],
    ]);
  });

  it("弹性班要打卡次数与净工时，固定班不要", () => {
    expect(issues({ ...flexible, requiredPunchCount: "" })).toEqual([
      ["requiredPunchCount", "App::RequiredPunchCountRequired"],
    ]);
    expect(issues({ ...flexible, workDurationMinutes: Number.NaN })).toEqual([
      ["workDurationMinutes", "App::WorkDurationRequired"],
    ]);
    expect(
      schema.safeParse({ ...flexible, type: "0", requiredPunchCount: "", workDurationMinutes: Number.NaN })
        .success,
    ).toBe(true);
  });
});

describe("overtime start time", () => {
  it("勾选次日提交成超过 24 小时的 TimeSpan，当日原样，未填不提交；读回时还原勾选", () => {
    expect(toOvertimeStartSpan({ overtimeStartTime: "06:00", overtimeStartTimeNextDay: true })).toBe("1.06:00:00");
    expect(toOvertimeStartSpan({ overtimeStartTime: "18:15", overtimeStartTimeNextDay: false })).toBe("18:15:00");
    expect(toOvertimeStartSpan({ overtimeStartTime: "", overtimeStartTimeNextDay: true })).toBeUndefined();
    expect(toOvertimeStartFields("1.06:00:00")).toEqual({
      overtimeStartTime: "06:00",
      overtimeStartTimeNextDay: true,
    });
  });
});
