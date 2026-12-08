import { describe, expect, it } from "vitest";
import { activeSettingsTab, visibleSettingsTabs } from "@/routes/_layout/_authed/settings/-tabs";

const EMAILING = "SettingManagement.Emailing";
const TIMEZONE = "SettingManagement.TimeZone";
const SYNC = "Attendance.Sync.Configure";

describe("visibleSettingsTabs", () => {
  it("每个页签只看自己的权限", () => {
    expect(visibleSettingsTabs({ [SYNC]: true })).toEqual(["wecom-sync"]);
    expect(visibleSettingsTabs({ [EMAILING]: true, [TIMEZONE]: true })).toEqual([
      "emailing",
      "timezone",
    ]);
    expect(visibleSettingsTabs({})).toEqual([]);
  });
});

describe("activeSettingsTab", () => {
  it("请求的页签可见就用它，否则落到第一个可见页签", () => {
    const visible = visibleSettingsTabs({ [TIMEZONE]: true, [SYNC]: true });
    expect(activeSettingsTab(visible, "wecom-sync")).toBe("wecom-sync");
    expect(activeSettingsTab(visible, "emailing")).toBe("timezone");
    expect(activeSettingsTab(visible, undefined)).toBe("timezone");
    expect(activeSettingsTab([], "wecom-sync")).toBeUndefined();
  });
});
