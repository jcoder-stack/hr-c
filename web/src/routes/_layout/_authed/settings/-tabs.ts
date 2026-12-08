import { isGranted } from "@jcoder-stack/abp-react/permissions";
import { AttendancePermissions, SettingManagementPermissions } from "@/permissions";

export const SETTINGS_TABS = ["emailing", "timezone", "wecom-sync"] as const;
export type SettingsTab = (typeof SETTINGS_TABS)[number];

const TAB_POLICY: Record<SettingsTab, string> = {
  emailing: SettingManagementPermissions.Emailing,
  timezone: SettingManagementPermissions.TimeZone,
  "wecom-sync": AttendancePermissions.Sync.Configure,
};

/** 任一页签的权限即可进入「设置」页。 */
export const SETTINGS_ANY_POLICIES: string[] = Object.values(TAB_POLICY);

export function visibleSettingsTabs(grantedPolicies: Record<string, boolean>): SettingsTab[] {
  return SETTINGS_TABS.filter((tab) => isGranted(grantedPolicies, TAB_POLICY[tab]));
}

/** 请求的页签不可见（无权限或未指定）时落到第一个可见页签。 */
export function activeSettingsTab(
  visible: SettingsTab[],
  requested: SettingsTab | undefined,
): SettingsTab | undefined {
  return requested !== undefined && visible.includes(requested) ? requested : visible[0];
}
