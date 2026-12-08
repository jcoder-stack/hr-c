import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import type {
  JcStackAttendanceScheduleAssignmentRuleDto,
  JcStackAttendanceScheduleCreateUpdateAssignmentRuleDto,
} from "@/api/models";
import { postApiAttendanceAssignmentRulesBody } from "@/api/schemas/assignment-rule/assignment-rule";
import { toDateInput, toDateOnly } from "@/components/attendance/time";

/** 一条规则管的人群来自部门还是标签，二者恰有一个。 */
export type RuleTargetKind = "department" | "tag";

export interface RuleFormValues {
  attendanceGroupId: string;
  targetKind: RuleTargetKind;
  departmentId: string;
  tagId: string;
  priority: number;
  includeSubDepartments: boolean;
  effectiveDate: string;
  expiryDate: string;
  excludedEmployeeIds: string[];
}

export const EMPTY_VALUES: RuleFormValues = {
  attendanceGroupId: "",
  targetKind: "department",
  departmentId: "",
  tagId: "",
  priority: 0,
  includeSubDepartments: false,
  effectiveDate: "",
  expiryDate: "",
  excludedEmployeeIds: [],
};

export function toValues(record: JcStackAttendanceScheduleAssignmentRuleDto): RuleFormValues {
  return {
    attendanceGroupId: record.attendanceGroupId ?? "",
    targetKind: record.tagId ? "tag" : "department",
    departmentId: record.departmentId ?? "",
    tagId: record.tagId ?? "",
    priority: record.priority ?? 0,
    includeSubDepartments: record.includeSubDepartments ?? false,
    effectiveDate: toDateInput(record.effectiveDate),
    expiryDate: toDateInput(record.expiryDate),
    excludedEmployeeIds: record.excludedEmployeeIds ?? [],
  };
}

/** 只发选中那一侧：两侧都带值时后端按「恰有一个」拒掉。优先级两侧共用同一字段，原样回传。 */
export function toInput(
  v: RuleFormValues,
): JcStackAttendanceScheduleCreateUpdateAssignmentRuleDto {
  const isTag = v.targetKind === "tag";
  return {
    attendanceGroupId: v.attendanceGroupId,
    departmentId: isTag ? undefined : v.departmentId,
    tagId: isTag ? v.tagId : undefined,
    priority: v.priority,
    includeSubDepartments: isTag ? false : v.includeSubDepartments,
    effectiveDate: v.effectiveDate,
    expiryDate: toDateOnly(v.expiryDate),
    excludedEmployeeIds: v.excludedEmployeeIds,
  };
}

/**
 * 让本规则压过（或让给）这些同档规则时，本规则该取的优先级。
 *
 * 数字只在本规则自己身上改：新建时它还没入库，没有实体可供服务端排序；改「对方」的优先级
 * 也需要它已经存在。两个方向都落在草稿上，创建与编辑就走同一条路。
 */
export function nextPriorityAgainst(others: number[], direction: "above" | "below"): number {
  if (others.length === 0) return 0;
  return direction === "above" ? Math.max(...others) + 1 : Math.min(...others) - 1;
}

/**
 * 以 POST body schema 为基底：两个 id 是 ABP 顺序 GUID，不符合 RFC 4122，生成 schema 的
 * `zod.uuid()` 会拒真实 id，格式校验交给后端，收紧成纯字符串；日期字段同理收紧成非空字符串。
 * 部门与标签都不能无条件必填——哪一个必填取决于选了哪种人群来源。
 */
export function createRuleSchema(L: Localize) {
  return postApiAttendanceAssignmentRulesBody
    .extend({
      attendanceGroupId: z.string().min(1, L("Form:Required")),
      targetKind: z.enum(["department", "tag"]),
      departmentId: z.string(),
      tagId: z.string(),
      priority: z.number(),
      includeSubDepartments: z.boolean(),
      effectiveDate: z.string().min(1, L("Form:Required")),
      expiryDate: z.string(),
      excludedEmployeeIds: z.array(z.string()),
    })
    .superRefine((value, ctx) => {
      if (value.targetKind === "department" && value.departmentId === "") {
        ctx.addIssue({ code: "custom", path: ["departmentId"], message: L("Form:Required") });
      }
      if (value.targetKind === "tag" && value.tagId === "") {
        ctx.addIssue({ code: "custom", path: ["tagId"], message: L("Form:Required") });
      }
      if (value.expiryDate !== "" && value.expiryDate < value.effectiveDate) {
        ctx.addIssue({
          code: "custom",
          path: ["expiryDate"],
          message: L("App::AssignmentExpiryBeforeEffective"),
        });
      }
    });
}
