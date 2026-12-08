import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useMutation } from "@tanstack/react-query";
import {
  deleteApiAttendanceAssignmentRulesIdExclusionsEmployeeId,
  postApiAttendanceAssignmentRulesIdExclusions,
  postApiAttendanceAssignmentRulesIdExclusionsPreview,
  postApiAttendanceAssignmentRulesPreview,
} from "@/api/endpoints/assignment-rule/assignment-rule";
import type {
  JcStackAttendanceScheduleAssignmentRuleDto,
  JcStackAttendanceSchedulePreviewAssignmentRuleDto,
} from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import type { ConfirmPlan } from "@/components/attendance/expansion-plan-dialog";

/**
 * 预览与正式保存吃同一个 DTO；排除名单由调用方替换，其余字段原样带上。
 * 部门与标签恰有一个有值，另一个必须缺省而不是空串，否则后端按「二者都填」拒绝。
 */
export function toRulePreviewDto(
  rule: JcStackAttendanceScheduleAssignmentRuleDto,
  excludedEmployeeIds: string[],
): JcStackAttendanceSchedulePreviewAssignmentRuleDto {
  return {
    id: rule.id,
    attendanceGroupId: rule.attendanceGroupId ?? "",
    departmentId: rule.departmentId || undefined,
    tagId: rule.tagId || undefined,
    priority: rule.priority ?? 0,
    includeSubDepartments: rule.includeSubDepartments ?? false,
    effectiveDate: rule.effectiveDate,
    expiryDate: rule.expiryDate,
    excludedEmployeeIds,
  };
}

/** 不在名单里就原样返回：恢复一个本来就没被排除的人不该改动规则。 */
export function withoutExcludedEmployee(
  rule: JcStackAttendanceScheduleAssignmentRuleDto,
  employeeId: string,
): string[] {
  return (rule.excludedEmployeeIds ?? []).filter((id) => id !== employeeId);
}

export function isEmployeeExcluded(
  rule: JcStackAttendanceScheduleAssignmentRuleDto,
  employeeId: string,
): boolean {
  return (rule.excludedEmployeeIds ?? []).includes(employeeId);
}

export interface RuleExclusionTarget {
  rule: JcStackAttendanceScheduleAssignmentRuleDto;
  employeeId: string;
}

export interface RuleExclusion {
  exclude: (target: RuleExclusionTarget) => void;
  restore: (target: RuleExclusionTarget) => void;
  pending: boolean;
}

/**
 * 「把某人从某条规则里排除 / 恢复」的唯一实现：分配抽屉与规则成员页签共用。
 *
 * 改排除名单会立刻对账分配，影响面和改规则本身一样大，所以两条路径都先预览、等用户在计划
 * 确认框里点头，之后才调正式接口。排除走后端专用的排除预览；恢复没有专用预览，用改过名单的
 * 整条规则走通用保存预览。用户取消时 mutationFn 返回 false，
 * `onApplied` 不触发——既不失效查询也不弹「已保存」。
 */
export function useRuleExclusion(options: {
  confirm: ConfirmPlan["confirm"];
  onApplied: (target: RuleExclusionTarget) => void;
}): RuleExclusion {
  const L = useLocalization();
  const { confirm, onApplied } = options;

  const reportError = useBackendErrorToast();

  const exclude = useMutation({
    mutationFn: async (target: RuleExclusionTarget) => {
      const plan = await postApiAttendanceAssignmentRulesIdExclusionsPreview(target.rule.id ?? "", {
        employeeId: target.employeeId,
      });
      if (!(await confirm(plan, L("App::AssignmentExcludeFromRule")))) return false;
      await postApiAttendanceAssignmentRulesIdExclusions(target.rule.id ?? "", {
        employeeId: target.employeeId,
      });
      return true;
    },
    onSuccess: (applied, target) => {
      if (applied) onApplied(target);
    },
    onError: reportError,
  });

  const restore = useMutation({
    mutationFn: async (target: RuleExclusionTarget) => {
      const plan = await postApiAttendanceAssignmentRulesPreview(
        toRulePreviewDto(target.rule, withoutExcludedEmployee(target.rule, target.employeeId)),
      );
      if (!(await confirm(plan, L("App::RuleRestore")))) return false;
      await deleteApiAttendanceAssignmentRulesIdExclusionsEmployeeId(
        target.rule.id ?? "",
        target.employeeId,
      );
      return true;
    },
    onSuccess: (applied, target) => {
      if (applied) onApplied(target);
    },
    onError: reportError,
  });

  return { exclude: exclude.mutate, restore: restore.mutate, pending: exclude.isPending || restore.isPending };
}
