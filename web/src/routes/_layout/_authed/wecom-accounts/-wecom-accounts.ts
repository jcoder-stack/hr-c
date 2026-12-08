import type { Status } from "@/components/abp/table/status-badge";
import { IMPORT_KIND } from "@/routes/_layout/_authed/imports/-imports";

/** 照后端 JcStack.Attendance.Directory.UnboundAccountReason 逐一对应。 */
export const UNBOUND_REASON = {
  NotInRoster: 0,
  DuplicateNameInRoster: 1,
  MultipleNamesForAccount: 2,
  EmployeeBoundToOtherAccount: 3,
  NoName: 4,
  UnboundByHr: 5,
} as const;

export const UNBOUND_REASON_KEYS: Record<number, string> = {
  [UNBOUND_REASON.NotInRoster]: "App::UnboundReason:NotInRoster",
  [UNBOUND_REASON.DuplicateNameInRoster]: "App::UnboundReason:DuplicateNameInRoster",
  [UNBOUND_REASON.MultipleNamesForAccount]: "App::UnboundReason:MultipleNamesForAccount",
  [UNBOUND_REASON.EmployeeBoundToOtherAccount]: "App::UnboundReason:EmployeeBoundToOtherAccount",
  [UNBOUND_REASON.NoName]: "App::UnboundReason:NoName",
  [UNBOUND_REASON.UnboundByHr]: "App::UnboundReason:UnboundByHr",
};

/** 照后端 JcStack.Attendance.Directory.UnboundAccountStatus 逐一对应。 */
export const UNBOUND_STATUS = {
  Pending: 0,
  Ignored: 1,
  Bound: 2,
} as const;

export const UNBOUND_STATUS_KEYS: Record<number, string> = {
  [UNBOUND_STATUS.Pending]: "App::UnboundStatus:Pending",
  [UNBOUND_STATUS.Ignored]: "App::UnboundStatus:Ignored",
  [UNBOUND_STATUS.Bound]: "App::UnboundStatus:Bound",
};

export const UNBOUND_STATUS_TONE: Record<number, Status> = {
  [UNBOUND_STATUS.Pending]: "warning",
  [UNBOUND_STATUS.Ignored]: "neutral",
  [UNBOUND_STATUS.Bound]: "success",
};

/** 照后端 JcStack.Attendance.Directory.ExternalIdBindingSource 逐一对应。 */
export const BINDING_SOURCE = {
  Legacy: 0,
  AutoByName: 1,
  Manual: 2,
} as const;

export const BINDING_SOURCE_KEYS: Record<number, string> = {
  [BINDING_SOURCE.Legacy]: "App::BindingSource:Legacy",
  [BINDING_SOURCE.AutoByName]: "App::BindingSource:AutoByName",
  [BINDING_SOURCE.Manual]: "App::BindingSource:Manual",
};

/** 待绑定可以绑定或忽略；已忽略仍可补绑；已绑定或没有权限就不再提供操作入口。 */
export function availableActions(
  status: number | undefined,
  canBind: boolean,
): { bind: boolean; ignore: boolean } {
  if (!canBind) return { bind: false, ignore: false };
  if (status === UNBOUND_STATUS.Pending) return { bind: true, ignore: true };
  if (status === UNBOUND_STATUS.Ignored) return { bind: true, ignore: false };
  return { bind: false, ignore: false };
}

/** rowsByKind 的键是生成类型里的种类名（Punch、Leave…），按 IMPORT_KIND 反查数值排序，
 *  只列有行数的种类，供预览里的「本次影响哪些导入」摘要用。 */
export function rowsByKindSummary(
  rows: Record<string, number | undefined> | null | undefined,
  kindLabel: (kind: number) => string,
): string {
  if (!rows) return "";
  const entries = Object.entries(rows)
    .map(([key, count]) => {
      const kind = key in IMPORT_KIND ? IMPORT_KIND[key as keyof typeof IMPORT_KIND] : Number(key);
      return { kind, count: count ?? 0 };
    })
    .filter((entry) => Number.isFinite(entry.kind) && entry.count > 0)
    .sort((a, b) => a.kind - b.kind);
  return entries.map((entry) => `${kindLabel(entry.kind)} ${entry.count}`).join(" · ");
}
