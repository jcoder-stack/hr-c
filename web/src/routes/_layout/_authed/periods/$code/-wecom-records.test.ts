import { describe, expect, it } from "vitest";
import { cellAppearance, headerGroups, imageLinks, leadCellAppearance } from "@/routes/_layout/_authed/periods/$code/-wecom-records";

describe("headerGroups", () => {
  it("merges adjacent columns of a group and keeps ungrouped columns apart", () => {
    const groups = headerGroups([
      { name: "时间" },
      { name: "账号" },
      { group: "上班1", name: "打卡时间" },
      { group: "上班1", name: "打卡状态" },
      { group: "下班1", name: "打卡时间" },
    ]);
    expect(groups).toEqual([
      { label: null, span: 1 },
      { label: null, span: 1 },
      { label: "上班1", span: 2 },
      { label: "下班1", span: 1 },
    ]);
  });

  it("draws a single header row when nothing is grouped", () => {
    expect(headerGroups([{ name: "日期" }, { name: "打卡设备" }])).toEqual([]);
  });
});

describe("imageLinks", () => {
  it("recognizes one or several http links", () => {
    expect(imageLinks("https://a.example/1.jpg")).toEqual(["https://a.example/1.jpg"]);
    expect(imageLinks("https://a.example/1.jpg,https://a.example/2.jpg")).toHaveLength(2);
  });

  it("leaves anything else as text so a script url never becomes a link", () => {
    expect(imageLinks("--")).toEqual([]);
    expect(imageLinks("javascript:alert(1)")).toEqual([]);
    expect(imageLinks("https://a.example/1.jpg 备注")).toEqual([]);
    expect(imageLinks(null)).toEqual([]);
  });
});

describe("cellAppearance", () => {
  it.each([
    [{ value: "缺卡（08:00）", tone: 1 }, "danger"],
    [{ value: "失效｜人脸识别", tone: 2 }, "muted"],
    [{ value: "正常(补卡)" }, "makeup"],
    [{ value: "08:00 17:30(补卡)", tone: null }, "makeup"],
    // 文件已经标了颜色的以文件为准
    [{ value: "失效(补卡)", tone: 2 }, "muted"],
    [{ value: "正常｜人脸识别" }, null],
    [undefined, null],
  ])("%j -> %s", (cell, expected) => {
    expect(cellAppearance(cell)).toBe(expected);
  });
});

describe("leadCellAppearance", () => {
  const date = { value: "2026/09/30 星期三" };
  it.each([
    ["red elsewhere in the row", [date, { value: "正常" }, { value: "缺卡", tone: 1 }], "danger"],
    ["red beats its own rest-day grey", [{ ...date, tone: 2 }, { value: "迟到5分钟", tone: 1 }], "danger"],
    ["rest day without red stays grey", [{ ...date, tone: 2 }, { value: "休息", tone: 2 }], "muted"],
    ["makeup or grey elsewhere is not an anomaly", [date, { value: "正常(补卡)" }, { value: "失效", tone: 2 }], null],
    ["no cells", null, null],
  ])("%s", (_, cells, expected) => {
    expect(leadCellAppearance(cells)).toBe(expected);
  });
});
