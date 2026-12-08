import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import type {
  JcStackAttendanceScheduleBatchCreateEmployeeAssignmentsDto,
  JcStackAttendanceScheduleCreateEmployeeAssignmentDto,
  JcStackAttendanceScheduleEmployeeAssignmentDto,
  JcStackAttendanceScheduleUpdateEmployeeAssignmentDto,
} from "@/api/models";
import {
  postApiAttendanceAssignmentsBatchBody,
  postApiAttendanceAssignmentsBody,
} from "@/api/schemas/employee-assignment/employee-assignment";
import { isMonday, mondayOf, toDateInput, toDateOnly } from "@/components/attendance/time";
import { WORK_PATTERN_TYPE } from "@/routes/_layout/_authed/attendance-groups/-group-form";

/** AssignmentSource 后端整型值：0 手工、1 部门规则展开、2 默认组兜底、3 标签规则展开、4 HR 花名册、5 企微规则。 */
export const ASSIGNMENT_SOURCE = {
  Manual: 0,
  DepartmentRule: 1,
  DefaultGroup: 2,
  TagRule: 3,
  Roster: 4,
  WeComRule: 5,
} as const;

export const ASSIGNMENT_SOURCE_KEYS: Record<number, string> = {
  [ASSIGNMENT_SOURCE.Manual]: "App::AssignmentSource:Manual",
  [ASSIGNMENT_SOURCE.DepartmentRule]: "App::AssignmentSource:DepartmentRule",
  [ASSIGNMENT_SOURCE.DefaultGroup]: "App::AssignmentSource:DefaultGroup",
  [ASSIGNMENT_SOURCE.TagRule]: "App::AssignmentSource:TagRule",
  [ASSIGNMENT_SOURCE.Roster]: "App::AssignmentSource:Roster",
  [ASSIGNMENT_SOURCE.WeComRule]: "App::AssignmentSource:WeComRule",
};

/** 规则展开出的行下次展开会被重新覆盖，界面据此禁止手工改它（见 assignments/index.tsx 的行菜单）。
 *  部门规则与标签规则一视同仁。 */
export function isRuleGenerated(source: number | undefined): boolean {
  return source === ASSIGNMENT_SOURCE.DepartmentRule || source === ASSIGNMENT_SOURCE.TagRule;
}

/** 规则展开、花名册导入、按企微规则生成的行，下次展开、重新导入或重建时会被覆盖，界面据此禁止手工改它；
 *  要调整这类人的考勤组，加一条手工分配（优先级最高）。 */
export function isSystemManaged(source: number | undefined): boolean {
  return isRuleGenerated(source) || source === ASSIGNMENT_SOURCE.Roster || source === ASSIGNMENT_SOURCE.WeComRule;
}

export function managedHintKey(source: number | undefined): string | undefined {
  if (isRuleGenerated(source)) return "App::AssignmentRuleManaged";
  if (source === ASSIGNMENT_SOURCE.Roster) return "App::AssignmentRosterManaged";
  if (source === ASSIGNMENT_SOURCE.WeComRule) return "App::AssignmentWeComRuleManaged";
  return undefined;
}

/**
 * 覆盖基准日只在有相位的排班模式下有意义：大小周与轮换按周翻相位、循环按序列错位；周排没有相位，
 * 字段整个不显示。`isMondayOnly` 为真时另需 isMonday/mondayOf 的就地校验，理由见后端
 * AssignmentAnchorNotMonday：大小周与轮换的基准必须落在周一，否则整周排班会错位。
 * 轮换组另给一句提示：乙组填组锚点 + N 周，HR 才知道这个字段是拿来分甲乙的。
 */
export function assignmentAnchorVisibility(workPatternType: number | undefined): {
  visible: boolean;
  isMondayOnly: boolean;
  hintKey: string;
} {
  const isRotation = workPatternType === WORK_PATTERN_TYPE.Rotation;
  return {
    visible:
      workPatternType === WORK_PATTERN_TYPE.AlternatingWeekly ||
      workPatternType === WORK_PATTERN_TYPE.Cycle ||
      isRotation,
    isMondayOnly: workPatternType === WORK_PATTERN_TYPE.AlternatingWeekly || isRotation,
    hintKey: isRotation ? "App::AssignmentAnchorOverrideRotationHint" : "App::AssignmentAnchorOverrideHint",
  };
}

/**
 * 编辑态提交前决定是否清空 `anchorDate`：只有确知目标组是周排（`assignmentAnchorVisibility`
 * 判定不可见）时才清空；组未查到（考勤组列表仍在加载或请求失败，`workPatternType` 为
 * `undefined`）不代表该组是周排，此时保留原值原样下发，交给后端 `SetAnchorDate` 校验，
 * 避免把一条循环/大小周分配已有的基准日覆盖误清空。
 */
export function resolveUpdateAnchorVisible(workPatternType: number | undefined): boolean {
  return workPatternType === undefined || assignmentAnchorVisibility(workPatternType).visible;
}

/** 分配 / 规则共用的区间形状：`expiryDate` 为空串、null 或 undefined 都表示无限期。 */
export interface DatePeriod {
  effectiveDate: string;
  expiryDate?: string | null;
}

/** 与后端 EmployeeAssignment.Overlaps 同一口径：区间两端闭合，只相接一天也算重叠。 */
export function periodsOverlap(a: DatePeriod, b: DatePeriod): boolean {
  const aEnd = a.expiryDate || null;
  const bEnd = b.expiryDate || null;
  return (bEnd === null || a.effectiveDate <= bEnd) && (aEnd === null || aEnd >= b.effectiveDate);
}

/**
 * 排班取分配的优先级是 手工 > 花名册 > 标签规则 > 部门规则 > 默认组，所以手工分配会在重叠区间内
 * 静默盖掉规则或花名册分配。找出会被这次手工分配盖掉的行，供表单提示，不阻断提交。
 * 编辑态要把正在编辑的这条排除掉，否则它会提示自己覆盖自己。
 */
export function findOverriddenRuleAssignments(
  assignments: JcStackAttendanceScheduleEmployeeAssignmentDto[],
  period: DatePeriod,
  editingId?: string,
): JcStackAttendanceScheduleEmployeeAssignmentDto[] {
  if (!period.effectiveDate) return [];
  return assignments.filter((item) => {
    if (!isSystemManaged(item.source) || !item.effectiveDate) return false;
    if (editingId !== undefined && item.id === editingId) return false;
    return periodsOverlap(period, { effectiveDate: item.effectiveDate, expiryDate: item.expiryDate });
  });
}

export interface AssignmentFormValues {
  employeeId: string;
  attendanceGroupId: string;
  effectiveDate: string;
  expiryDate: string;
  anchorDate: string;
}

export const EMPTY_VALUES: AssignmentFormValues = {
  employeeId: "",
  attendanceGroupId: "",
  effectiveDate: "",
  expiryDate: "",
  anchorDate: "",
};

export function toValues(
  record: JcStackAttendanceScheduleEmployeeAssignmentDto,
): AssignmentFormValues {
  return {
    employeeId: record.employeeId ?? "",
    attendanceGroupId: record.attendanceGroupId ?? "",
    effectiveDate: toDateInput(record.effectiveDate),
    expiryDate: toDateInput(record.expiryDate),
    anchorDate: toDateInput(record.anchorDate),
  };
}

/**
 * `anchorVisible` 由调用方按当前所选考勤组的排班模式算出（见 assignmentAnchorVisibility）。
 * 字段隐藏时即便表单状态里还留着切组前输入的值也不下发，与 attendance-groups 的
 * workPattern.anchorDate 同一处理方式。
 */
export function toCreateInput(
  v: AssignmentFormValues,
  anchorVisible: boolean,
): JcStackAttendanceScheduleCreateEmployeeAssignmentDto {
  return {
    employeeId: v.employeeId,
    attendanceGroupId: v.attendanceGroupId,
    effectiveDate: v.effectiveDate,
    expiryDate: toDateOnly(v.expiryDate),
    anchorDate: anchorVisible ? toDateOnly(v.anchorDate) : undefined,
  };
}

/** PUT 的 DTO 没有 employeeId：分配建立后换人只能删了重建，见 createAssignmentSchema 的注释。 */
export function toUpdateInput(
  v: AssignmentFormValues,
  anchorVisible: boolean,
): JcStackAttendanceScheduleUpdateEmployeeAssignmentDto {
  return {
    attendanceGroupId: v.attendanceGroupId,
    effectiveDate: v.effectiveDate,
    expiryDate: toDateOnly(v.expiryDate),
    anchorDate: anchorVisible ? toDateOnly(v.anchorDate) : undefined,
  };
}

/**
 * 以 POST body schema 为基底：employeeId/attendanceGroupId 是 ABP 顺序 GUID，不符合 RFC 4122，
 * 生成 schema 的 `zod.uuid()` 会拒真实 id，格式校验交给后端；effectiveDate/expiryDate 表单值
 * 恒为字符串，未填时是空串而非 undefined/null，与生成 schema 的可选/可空类型不兼容，一并
 * 收紧成纯字符串。
 *
 * 编辑态不要求 employeeId：PUT 的 DTO 里根本没有这个字段，改人只能删了重建，
 * 界面上把员工选择器设为 disabled 并给一句提示。
 *
 * `resolveWorkPatternType` 按表单当前选中的考勤组查出其排班模式，用于覆盖基准日的就地校验：
 * 大小周与轮换必须落在周一（同后端 AssignmentAnchorNotMonday），与 attendance-groups 表单里
 * anchorDate 的 isMonday/mondayOf 校验同一算法与同一句文案，二者应保持一致。
 */
export function createAssignmentSchema(
  L: Localize,
  mode: "create" | "edit",
  resolveWorkPatternType: (attendanceGroupId: string) => number | undefined,
) {
  return postApiAttendanceAssignmentsBody
    .extend({
      employeeId: z.string(),
      attendanceGroupId: z.string(),
      effectiveDate: z.string().min(1, L("Form:Required")),
      expiryDate: z.string(),
      anchorDate: z.string(),
    })
    .superRefine((value, ctx) => {
      if (value.expiryDate !== "" && value.expiryDate < value.effectiveDate) {
        ctx.addIssue({
          code: "custom",
          path: ["expiryDate"],
          message: L("App::AssignmentExpiryBeforeEffective"),
        });
      }
      if (mode === "create" && value.employeeId === "") {
        ctx.addIssue({
          code: "custom",
          path: ["employeeId"],
          message: L("App::AssignmentEmployeeRequired"),
        });
      }
      if (
        value.anchorDate !== "" &&
        assignmentAnchorVisibility(resolveWorkPatternType(value.attendanceGroupId)).isMondayOnly &&
        !isMonday(value.anchorDate)
      ) {
        ctx.addIssue({
          code: "custom",
          path: ["anchorDate"],
          message: L("App::AnchorMustBeMonday", mondayOf(value.anchorDate)),
        });
      }
    });
}

export interface BatchFormValues {
  employeeIds: string[];
  attendanceGroupId: string;
  effectiveDate: string;
  expiryDate: string;
  anchorDate: string;
  closeExistingManual: boolean;
}

/** 同 toCreateInput：字段隐藏时不下发切组前残留的输入值。 */
export function toBatchInput(
  v: BatchFormValues,
  anchorVisible: boolean,
): JcStackAttendanceScheduleBatchCreateEmployeeAssignmentsDto {
  return {
    employeeIds: v.employeeIds,
    attendanceGroupId: v.attendanceGroupId,
    effectiveDate: v.effectiveDate,
    expiryDate: toDateOnly(v.expiryDate),
    anchorDate: anchorVisible ? toDateOnly(v.anchorDate) : undefined,
    closeExistingManual: v.closeExistingManual,
  };
}

/** 同 createAssignmentSchema：以批量端点的 body schema 为基底，收紧 Guid 与日期字段的类型，
 *  基准日的周一校验与单条表单同一算法同一文案。 */
export function createBatchSchema(
  L: Localize,
  resolveWorkPatternType: (attendanceGroupId: string) => number | undefined,
) {
  return postApiAttendanceAssignmentsBatchBody
    .extend({
      employeeIds: z.array(z.string()).min(1, L("App::AssignmentEmployeeRequired")),
      attendanceGroupId: z.string(),
      effectiveDate: z.string().min(1, L("Form:Required")),
      expiryDate: z.string(),
      anchorDate: z.string(),
      closeExistingManual: z.boolean(),
    })
    .superRefine((value, ctx) => {
      if (value.expiryDate !== "" && value.expiryDate < value.effectiveDate) {
        ctx.addIssue({
          code: "custom",
          path: ["expiryDate"],
          message: L("App::AssignmentExpiryBeforeEffective"),
        });
      }
      if (
        value.anchorDate !== "" &&
        assignmentAnchorVisibility(resolveWorkPatternType(value.attendanceGroupId)).isMondayOnly &&
        !isMonday(value.anchorDate)
      ) {
        ctx.addIssue({
          code: "custom",
          path: ["anchorDate"],
          message: L("App::AnchorMustBeMonday", mondayOf(value.anchorDate)),
        });
      }
    });
}
