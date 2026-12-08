import { z } from "zod";
import type { JcStackAttendancePolicyPolicyVersionDto } from "@/api/models";
import { addDays, toDateInput } from "@/components/attendance/time";

export const VERSION_MODE = { Correct: "correct", New: "new" } as const;

/** 考勤组与班次表单共用的「这次保存落在哪一版」。日期一律 yyyy-MM-dd，空串表示没有生效日的那一版。 */
export interface PolicyVersionFormValues {
  versionMode: string;
  /** 表单当前载入的那一版的生效日。 */
  versionFrom: string;
  /** 「从某天起用新规则」填的日期。 */
  newVersionFrom: string;
  /** 已有各版的生效日，只供校验新日期是否撞上已有版本。 */
  versionDates: string[];
}

export const EMPTY_VERSION_VALUES: PolicyVersionFormValues = {
  versionMode: VERSION_MODE.Correct,
  versionFrom: "",
  newVersionFrom: "",
  versionDates: [],
};

const VERSION_FIELDS: ReadonlySet<string> = new Set(["versionMode", "versionFrom", "newVersionFrom", "versionDates"]);

/** 规则本身有没有没保存的修改。只选了保存方式、填了新生效日不算：切到别的版本时这些本来就要重置。 */
export function hasUnsavedRuleEdits(fieldMeta: Record<string, { isDirty?: boolean } | undefined>): boolean {
  return Object.entries(fieldMeta).some(([name, meta]) => meta?.isDirty === true && !VERSION_FIELDS.has(name.split(/[.[]/)[0]));
}

export const policyVersionShape = {
  versionMode: z.string(),
  versionFrom: z.string(),
  newVersionFrom: z.string(),
  versionDates: z.array(z.string()),
};

export function versionFormValues(record: {
  rulesEffectiveFrom?: string | null;
  versions?: JcStackAttendancePolicyPolicyVersionDto[] | null;
}): PolicyVersionFormValues {
  const versionFrom = toDateInput(record.rulesEffectiveFrom);
  const versionDates = (record.versions ?? []).map((version) => toDateInput(version.effectiveFrom));
  return {
    versionMode: VERSION_MODE.Correct,
    versionFrom,
    newVersionFrom: "",
    versionDates,
  };
}

/** 提交给后端的 effectiveFrom：等于已有版本的日期即原地修正那一版，其它日期即从那天起新增一版。 */
export function effectiveFromOf(value: PolicyVersionFormValues): string | null {
  const date = value.versionMode === VERSION_MODE.New ? value.newVersionFrom : value.versionFrom;
  return date || null;
}

/**
 * 修正的是不是没有生效日的那一版（最早一版）。已分版本后，空的生效日在后端也可能是漏传，
 * 要带上这个标记才算指它；只有这一版时带不带都一样。
 */
export function undatedVersionOf(value: PolicyVersionFormValues): boolean {
  return value.versionMode !== VERSION_MODE.New && value.versionFrom === "";
}

/**
 * 新增一版时日期必填；填了已有版本的日期后端会当成修正那一版，
 * 与 HR 选的「用新规则」不是一回事，所以拦下来让她去点那一版。
 */
export function versionSaveIssue(value: PolicyVersionFormValues): "required" | "taken" | null {
  if (value.versionMode !== VERSION_MODE.New) return null;
  if (!value.newVersionFrom) return "required";
  return value.versionDates.includes(value.newVersionFrom) ? "taken" : null;
}

/**
 * 取某一版要传给 `version?date=` 的日期。只有一版且没有生效日时不传；
 * 没有生效日的最早一版管着下一版生效之前的所有日子，用下一版的前一天取它。
 */
export function versionLookupDate(
  versions: readonly JcStackAttendancePolicyPolicyVersionDto[],
  index: number,
): string | undefined {
  const own = toDateInput(versions[index]?.effectiveFrom);
  if (own) return own;
  const next = toDateInput(versions[index + 1]?.effectiveFrom);
  return next ? addDays(next, -1) : undefined;
}
