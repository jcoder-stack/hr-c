import { describe, expect, it } from "vitest";
import {
  effectiveFromOf,
  EMPTY_VERSION_VALUES,
  hasUnsavedRuleEdits,
  undatedVersionOf,
  versionLookupDate,
  versionSaveIssue,
} from "./policy-version";

const dated = ["2026-07-01", "2026-10-01"];

describe("effectiveFromOf", () => {
  it.each([
    ["修正没有生效日的唯一一版不带日期", { versionMode: "correct", versionFrom: "" }, null],
    ["修正某一版带它自己的生效日", { versionMode: "correct", versionFrom: "2026-07-01", newVersionFrom: "2026-11-01" }, "2026-07-01"],
    ["新增一版带填的日期", { versionMode: "new", versionFrom: "2026-07-01", newVersionFrom: "2026-11-01" }, "2026-11-01"],
  ])("%s", (_, values, expected) => {
    expect(effectiveFromOf({ ...EMPTY_VERSION_VALUES, ...values })).toBe(expected);
  });
});

describe("versionSaveIssue", () => {
  it.each([
    ["修正模式不看新日期", { versionMode: "correct", newVersionFrom: "" }, null],
    ["新增一版必须填日期", { versionMode: "new", newVersionFrom: "" }, "required"],
    ["新日期撞上已有版本要拦", { versionMode: "new", newVersionFrom: "2026-10-01" }, "taken"],
    ["新日期没人用过就放行", { versionMode: "new", newVersionFrom: "2026-11-01" }, null],
  ])("%s", (_, values, expected) => {
    expect(versionSaveIssue({ ...EMPTY_VERSION_VALUES, versionDates: dated, ...values })).toBe(expected);
  });
});

describe("versionLookupDate", () => {
  it.each([
    ["唯一且没有生效日的一版不传日期", [{ effectiveFrom: null }], 0, undefined],
    ["带生效日的一版用它自己的日期", [{ effectiveFrom: null }, { effectiveFrom: "2026-10-01" }], 1, "2026-10-01"],
    ["没有生效日的最早一版用下一版的前一天", [{ effectiveFrom: null }, { effectiveFrom: "2026-10-01" }], 0, "2026-09-30"],
  ])("%s", (_, versions, index, expected) => {
    expect(versionLookupDate(versions, index)).toBe(expected);
  });
});

describe("hasUnsavedRuleEdits", () => {
  it.each([
    ["改了规则字段", { name: { isDirty: true }, versionMode: { isDirty: false } }, true],
    ["改了数组里的一项", { "segments[0].start": { isDirty: true } }, true],
    ["只选了保存方式、填了新生效日，不算", { versionMode: { isDirty: true }, newVersionFrom: { isDirty: true }, name: { isDirty: false } }, false],
    ["什么都没动", {}, false],
  ])("%s", (_, fieldMeta, expected) => {
    expect(hasUnsavedRuleEdits(fieldMeta)).toBe(expected);
  });
});

describe("undatedVersionOf", () => {
  it.each([
    ["修正没有生效日的最早一版，要明说", { versionMode: "correct", versionFrom: "" }, true],
    ["修正带生效日的一版，不带标记", { versionMode: "correct", versionFrom: "2026-07-01" }, false],
    ["从最早一版出发另起一版，不带标记", { versionMode: "new", versionFrom: "", newVersionFrom: "2026-11-01" }, false],
  ])("%s", (_, values, expected) => {
    expect(undatedVersionOf({ ...EMPTY_VERSION_VALUES, ...values })).toBe(expected);
  });
});
