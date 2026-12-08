import type { Localize } from "@jcoder-stack/abp-react/react";
import type { JcStackAttendanceSyncWeComApprovalControlGroupDto } from "@/api/models";
import type { ComboboxOption } from "@/components/combobox/use-combobox-options";

export type ApprovalKind = "leave" | "outing" | "trip" | "makeup";

export type ApprovalFieldKey =
  | "leaveReason"
  | "leaveCategory"
  | "outingReason"
  | "outingLocation"
  | "tripReason"
  | "tripDestination"
  | "makeupReason";

export interface ApprovalFieldDef {
  key: ApprovalFieldKey;
  kind: ApprovalKind;
  labelKey: string;
}

export const APPROVAL_KINDS: readonly ApprovalKind[] = ["leave", "outing", "trip", "makeup"];

export const APPROVAL_FIELDS: readonly ApprovalFieldDef[] = [
  { key: "leaveReason", kind: "leave", labelKey: "App::ApprovalFieldLeaveReason" },
  { key: "leaveCategory", kind: "leave", labelKey: "App::ApprovalFieldLeaveCategory" },
  { key: "outingReason", kind: "outing", labelKey: "App::ApprovalFieldOutingReason" },
  { key: "outingLocation", kind: "outing", labelKey: "App::ApprovalFieldOutingLocation" },
  { key: "tripReason", kind: "trip", labelKey: "App::ApprovalFieldTripReason" },
  { key: "tripDestination", kind: "trip", labelKey: "App::ApprovalFieldTripDestination" },
  { key: "makeupReason", kind: "makeup", labelKey: "App::ApprovalFieldMakeupReason" },
];

/**
 * 某类审批的可选控件：先列读取到的控件（后端已排序），再把已保存但不在其中的 ID 补回，
 * 保存时才不会因为没点【读取控件】或最近单据里没有而丢掉已配置的 ID。
 */
export function controlOptions(
  group: JcStackAttendanceSyncWeComApprovalControlGroupDto | undefined,
  saved: readonly string[],
  L: Localize,
): ComboboxOption[] {
  const options: ComboboxOption[] = [];
  const seen = new Set<string>();
  for (const control of group?.controls ?? []) {
    const id = control.id ?? "";
    if (id === "" || seen.has(id)) continue;
    seen.add(id);
    const title = control.title ?? "";
    options.push({
      value: id,
      label: title === "" ? id : L("App::ApprovalFieldOption", title, id),
    });
  }
  if (group === undefined) {
    for (const id of saved) {
      if (!seen.has(id)) {
        seen.add(id);
        options.push({ value: id, label: id });
      }
    }
    return options;
  }
  for (const id of saved) {
    if (seen.has(id)) continue;
    seen.add(id);
    options.push({ value: id, label: L("App::ApprovalFieldNotInRecent", id) });
  }
  return options;
}
