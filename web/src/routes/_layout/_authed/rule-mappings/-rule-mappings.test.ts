import { describe, expect, it } from "vitest";
import {
  matchesFullNameOnly,
  pageMappings,
  unregisteredRange,
} from "@/routes/_layout/_authed/rule-mappings/-rule-mappings";

describe("unregisteredRange", () => {
  it.each([
    ["2026-11-11", "2026-10-01", "2026-11-30"],
    // 一月往前是上一年十二月
    ["2027-01-05", "2026-12-01", "2027-01-31"],
    // 闰年二月末
    ["2028-02-10", "2028-01-01", "2028-02-29"],
    ["2026-03-31", "2026-02-01", "2026-03-31"],
  ])("%s → %s ~ %s", (today, from, to) => {
    expect(unregisteredRange(today)).toEqual({ from, to });
  });
});

describe("matchesFullNameOnly", () => {
  it.each([
    ["考勤组7", false],
    ["考勤组7（职能8点）", true],
    ["考勤组7(职能8点)", true],
    ["考勤组7）", true],
    ["", false],
    [null, false],
  ])("%s → %s", (name, expected) => {
    expect(matchesFullNameOnly(name)).toBe(expected);
  });
});

describe("pageMappings", () => {
  const items = [
    { id: "1", name: "考勤组7", effectiveFrom: "2026-06-01", effectiveTo: null },
    { id: "2", name: "考勤组10", effectiveFrom: "2026-01-01", effectiveTo: "2026-05-31" },
    { id: "3", name: "生产A班", effectiveFrom: "2026-03-01", effectiveTo: null },
  ];

  it("切页后总数仍是筛选后的全部行数，页脚才不会说谎", () => {
    const page = pageMappings(items, { SkipCount: 2, MaxResultCount: 2 });
    expect(page.items.map((row) => row.id)).toEqual(["3"]);
    expect(page.totalCount).toBe(3);
  });

  it("搜索只按名称，并在切页之前生效", () => {
    const page = pageMappings(items, { Filter: " 考勤组 ", SkipCount: 0, MaxResultCount: 1 });
    expect(page.items.map((row) => row.id)).toEqual(["1"]);
    expect(page.totalCount).toBe(2);
  });

  it.each([
    ["name", ["1", "2", "3"]],
    ["effectiveFrom desc", ["1", "3", "2"]],
    // 一直有效的排在有截止日的之后
    ["effectiveTo", ["2", "1", "3"]],
    // 不认识的字段保持后端顺序
    ["unknown desc", ["1", "2", "3"]],
  ])("排序 %s", (Sorting, ids) => {
    expect(pageMappings(items, { Sorting }).items.map((row) => row.id)).toEqual(ids);
  });
});
