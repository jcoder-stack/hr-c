import { describe, expect, it } from "vitest";
import { parseAutoSyncTimes } from "@/routes/_layout/_authed/settings/-wecom-sync-form";

describe("parseAutoSyncTimes", () => {
  it.each([
    ["不填就是不自动同步", "", []],
    ["中英文逗号、顿号、空格都能分隔，结果去重并按时间排好", "23:00，08:30、 12:00,08:30", ["08:30", "12:00", "23:00"]],
    ["有一项不是 HH:mm 就整体不认", "08:30, 8点半", null],
    ["超出钟点范围不认", "24:00", null],
    ["少写前导零不认，免得 8:30 和 08:30 排序错位", "8:30", null],
  ])("%s", (_, text, expected) => {
    expect(parseAutoSyncTimes(text)).toEqual(expected);
  });
});
