import { describe, expect, it } from "vitest";
import messages from "@/i18n/app-messages.json";
import { chosenSyncRange, SYNC_BLOCK, syncBlockMessage } from "@/routes/_layout/_authed/periods/$code/-wecom-sync-button";

const zh = messages["zh-Hans"].App as Record<string, string>;

describe("syncBlockMessage", () => {
  it("可同步时不给原因", () => {
    expect(syncBlockMessage(SYNC_BLOCK.None)).toBeNull();
    expect(syncBlockMessage(undefined)).toBeNull();
  });

  it("每种被挡的情形都有自己的原因文案", () => {
    const blocks = [
      SYNC_BLOCK.NotConfigured,
      SYNC_BLOCK.NotBound,
      SYNC_BLOCK.Left,
      SYNC_BLOCK.PeriodClosed,
      SYNC_BLOCK.BeforeSyncFrom,
      SYNC_BLOCK.PeriodNotStarted,
    ];
    const keys = blocks.map((block) => syncBlockMessage(block));
    expect(new Set(keys).size).toBe(blocks.length);
    for (const key of keys) expect(zh[key?.replace("App::", "") ?? ""]).toBeTruthy();
  });

  it("已离职的员工提示改为导入文件", () => {
    const key = syncBlockMessage(SYNC_BLOCK.Left)?.replace("App::", "") ?? "";
    expect(zh[key]).toContain("请导入文件");
  });
});

describe("chosenSyncRange", () => {
  const day = (iso: string) => new Date(`${iso}T00:00:00`);
  it.each([
    // 整段在可同步范围内
    ["2026-11-03", "2026-11-05", { from: "2026-11-03", to: "2026-11-05" }],
    // 贴着两端
    ["2026-11-01", "2026-11-11", { from: "2026-11-01", to: "2026-11-11" }],
    // 起点早于范围、终点晚于范围：不放行
    ["2026-10-30", "2026-11-02", null],
    ["2026-11-10", "2026-11-12", null],
  ])("%s 至 %s", (from, to, expected) => {
    expect(chosenSyncRange({ from: day(from), to: day(to) }, "2026-11-01", "2026-11-11")).toEqual(expected);
  });

  it("起止没选全时不放行", () => {
    expect(chosenSyncRange({ from: day("2026-11-03") }, "2026-11-01", "2026-11-11")).toBeNull();
    expect(chosenSyncRange(undefined, "2026-11-01", "2026-11-11")).toBeNull();
  });
});
