import type { JcStackAttendanceSyncWeComPeriodSyncGroupDto as GroupDto } from "@/api/models";
import { AttendancePermissions } from "@/permissions";

/** 照后端 SyncRunItemType，只列整周期同步会记的类。 */
export const SYNC_ITEM_TYPE = {
  MemberDeleted: 12,
  ApprovalNotFound: 13,
  UnrecognizedApproval: 14,
  RecalculationSkipped: 15,
  MemberListSuspicious: 16,
  NeedsFileUpload: 23,
  AccountNotMatched: 24,
  OtherPeriodNeedsRecalculation: 25,
  PunchDayNotInReport: 26,
  ApiPunchRemoved: 27,
  InferredLeaveChanged: 28,
} as const;

const TITLE_KEYS = new Map<number, string>(
  Object.entries(SYNC_ITEM_TYPE).map(([name, type]) => [type, `App::WeComPeriodSyncGroup:${name}`]),
);

/** 后端新增的类前端还认不出时用通用标题，内容照列。 */
export function syncGroupTitleKey(type: number | undefined): string {
  return TITLE_KEYS.get(type ?? -1) ?? "App::WeComPeriodSyncGroup:Other";
}

const HINT_KEYS = new Map<number, string>([
  [SYNC_ITEM_TYPE.NeedsFileUpload, "App::WeComPeriodSyncNeedsFileHint"],
  [SYNC_ITEM_TYPE.AccountNotMatched, "App::WeComPeriodSyncUnmatchedHint"],
  [SYNC_ITEM_TYPE.InferredLeaveChanged, "App::WeComPeriodSyncInferredLeaveHint"],
  [SYNC_ITEM_TYPE.MemberDeleted, "App::WeComPeriodSyncMemberDeletedHint"],
  [SYNC_ITEM_TYPE.UnrecognizedApproval, "App::WeComPeriodSyncUnrecognizedHint"],
  [SYNC_ITEM_TYPE.ApprovalNotFound, "App::WeComPeriodSyncApprovalNotFoundHint"],
  [SYNC_ITEM_TYPE.RecalculationSkipped, "App::WeComPeriodSyncRecalculationSkippedHint"],
  [SYNC_ITEM_TYPE.OtherPeriodNeedsRecalculation, "App::WeComPeriodSyncOtherPeriodHint"],
  [SYNC_ITEM_TYPE.MemberListSuspicious, "App::WeComPeriodSyncMemberListHint"],
  [SYNC_ITEM_TYPE.ApiPunchRemoved, "App::WeComPeriodSyncPunchRemovedHint"],
]);

export function syncGroupHintKey(type: number | undefined): string | undefined {
  return HINT_KEYS.get(type ?? -1);
}

/** 一条记录对应一个人的类。 */
const PEOPLE_TYPES = new Set<number>([
  SYNC_ITEM_TYPE.NeedsFileUpload,
  SYNC_ITEM_TYPE.MemberDeleted,
  SYNC_ITEM_TYPE.InferredLeaveChanged,
]);

/** 类的数量单位：人、账号，其余按条。 */
export function syncGroupCountKey(type: number | undefined): string {
  if (type === SYNC_ITEM_TYPE.AccountNotMatched) return "App::WeComPeriodSyncCount:Accounts";
  return PEOPLE_TYPES.has(type ?? -1) ? "App::ScheduleAnomaly:People" : "App::WeComPeriodSyncCount:Items";
}

const IMPORTS = { to: "/imports", label: "App::WeComPeriodSyncNeedsFileLink", policy: AttendancePermissions.Imports.Default } as const;

/** 有对应页的类才给按钮；`policy` 是目标页的路由权限。 */
export function syncGroupTarget(type: number | undefined) {
  switch (type) {
    case SYNC_ITEM_TYPE.NeedsFileUpload:
    case SYNC_ITEM_TYPE.MemberDeleted:
    case SYNC_ITEM_TYPE.ApprovalNotFound:
      return IMPORTS;
    case SYNC_ITEM_TYPE.AccountNotMatched:
      return { to: "/wecom-accounts", label: "App::WeComPeriodSyncUnmatchedLink", policy: AttendancePermissions.Employees.Default } as const;
    case SYNC_ITEM_TYPE.InferredLeaveChanged:
      return { to: "/employees", label: "App::WeComPeriodSyncEmployeesLink", policy: AttendancePermissions.Employees.Default } as const;
    case SYNC_ITEM_TYPE.OtherPeriodNeedsRecalculation:
      return { to: "/periods", label: "App::WeComPeriodSyncPeriodsLink", policy: AttendancePermissions.Periods.Default } as const;
    default:
      return undefined;
  }
}

/** 有权限且人数 > 0 才有企微无记录这一类。 */
export function syncToHandle(groups: GroupDto[], noRecord: { people?: number } | undefined): ("noRecord" | GroupDto)[] {
  return (noRecord?.people ?? 0) > 0 ? ["noRecord", ...groups] : groups;
}
