import { describe, expect, it } from "vitest";
import { shiftMatchNote } from "./shift-match";

describe("shiftMatchNote", () => {
  it.each([
    ["按卡定的天注「按打卡」", 4, "2026-09-10", "byPunch"],
    ["按单据定的天注「按假勤单据」", 5, "2026-09-10", "byRequest"],
    ["只有下班卡的天按默认班次", 7, "2026-09-10", "byDefault"],
    ["待定的过去日：已经没有上班卡", 6, "2026-09-10", "pendingPast"],
    ["待定的今天：人还可能来打卡", 6, "2026-10-20", "pendingFuture"],
    ["待定的未来日", 6, "2026-10-21", "pendingFuture"],
    ["规则给的班次不注记", 3, "2026-09-10", null],
    ["人改过的班次不注记", 0, "2026-09-10", null],
    ["没有来源不注记", undefined, "2026-09-10", null],
  ])("%s", (_label, decidedBy, date, expected) => {
    expect(shiftMatchNote(decidedBy, date, "2026-10-20")).toBe(expected);
  });
});
