import { describe, expect, it } from "vitest";
import { shiftTimeline } from "@/routes/_layout/_authed/shifts/-shift-overview";

const base = {
  type: "0",
  segments: [],
  restBreaks: [],
  flexInStart: "",
  flexInEnd: "",
  workDurationMinutes: Number.NaN,
  lunchStart: "",
  lunchEnd: "",
  overtimeStartTime: "",
  overtimeStartTimeNextDay: false,
  punchWindowStart: "",
  punchWindowEnd: "",
  punchWindowEndNextDay: false,
};
const seg = (start: string, end: string, startNextDay = false, endNextDay = false) => ({
  start,
  end,
  startNextDay,
  endNextDay,
});

describe("shiftTimeline", () => {
  it("跨零点的夜班：次日时刻加 24 小时，横轴盖住窗口并标出零点", () => {
    const t = shiftTimeline({
      ...base,
      segments: [seg("20:00", "02:00", false, true), seg("04:00", "08:00", true, true)],
      punchWindowStart: "18:00",
      punchWindowEnd: "14:00",
      punchWindowEndNextDay: true,
    });
    expect(t?.segments).toEqual([
      [1200, 1560],
      [1680, 1920],
    ]);
    expect([t?.lo, t?.hi, t?.midnight]).toEqual([1080, 2280, true]);
  });

  it("弹性班最晚在岗到「最晚到岗 + 净工时 + 午休」", () => {
    const t = shiftTimeline({
      ...base,
      type: "1",
      flexInStart: "08:00",
      flexInEnd: "09:00",
      workDurationMinutes: 480,
      lunchStart: "12:00",
      lunchEnd: "13:30",
    });
    expect(t?.flex).toEqual({ arrive: [480, 540], stay: [540, 1110] });
  });

  it("自由打卡没配窗口时按自然日画一整天，不画午休", () => {
    const t = shiftTimeline({
      ...base,
      type: "2",
      lunchStart: "12:00",
      lunchEnd: "13:00",
    });
    expect([t?.free, t?.lunch]).toEqual([[0, 1440], null]);
  });

  it("夜班零点之后的班内休息画在次日，只有固定班画", () => {
    const values = {
      ...base,
      segments: [seg("20:00", "06:00", false, true)],
      restBreaks: [seg("22:00", "22:10"), seg("02:00", "02:10", true, true)],
    };
    expect(shiftTimeline(values)?.breaks).toEqual([
      [1320, 1330],
      [1560, 1570],
    ]);
    expect(shiftTimeline({ ...values, type: "2" })?.breaks).toEqual([]);
  });

  it.each([
    ["一段都没填", [seg("", "")]],
    ["结束不晚于开始", [seg("17:00", "08:00")]],
  ])("固定班%s时没有可画的东西", (_, segments) => {
    expect(shiftTimeline({ ...base, segments })).toBeNull();
  });
});
