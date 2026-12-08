import { describe, expect, it } from "vitest";
import { SYNC_ITEM_TYPE, syncGroupCountKey, syncGroupTarget, syncGroupTitleKey, syncToHandle } from "@/routes/_layout/_authed/periods/$code/-wecom-sync-result";

describe("syncToHandle", () => {
  const groups = [{ type: 23 as const, items: [] }, { type: 24 as const, items: [] }];

  it.each([
    ["没有权限或还没查到", undefined, groups],
    ["没有人", { people: 0 }, groups],
    ["有人", { people: 3 }, ["noRecord", ...groups]],
  ])("企微无记录：%s", (_, summary, expected) => {
    expect(syncToHandle(groups, summary)).toEqual(expected);
  });
});

describe("syncGroupTitleKey", () => {
  it("认不出的类用通用标题，不消失", () => {
    expect(syncGroupTitleKey(99)).toBe(syncGroupTitleKey(undefined));
    expect(syncGroupTitleKey(99)).not.toBe(syncGroupTitleKey(23));
  });
});

describe("syncGroupTarget", () => {
  it.each([
    [SYNC_ITEM_TYPE.NeedsFileUpload, "/imports"],
    [SYNC_ITEM_TYPE.AccountNotMatched, "/wecom-accounts"],
    [SYNC_ITEM_TYPE.PunchDayNotInReport, undefined],
    [99, undefined],
  ])("%s -> %s", (type, to) => {
    expect(syncGroupTarget(type)?.to).toBe(to);
  });
});

describe("syncGroupCountKey", () => {
  it.each([
    [SYNC_ITEM_TYPE.NeedsFileUpload, "App::ScheduleAnomaly:People"],
    [SYNC_ITEM_TYPE.AccountNotMatched, "App::WeComPeriodSyncCount:Accounts"],
    // 旧记录一人一天一条，按人数会数重
    [SYNC_ITEM_TYPE.PunchDayNotInReport, "App::WeComPeriodSyncCount:Items"],
    [99, "App::WeComPeriodSyncCount:Items"],
  ])("%s -> %s", (type, key) => {
    expect(syncGroupCountKey(type)).toBe(key);
  });
});
