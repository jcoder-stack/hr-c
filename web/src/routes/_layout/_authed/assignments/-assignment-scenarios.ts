import type { GetApiAttendanceAssignmentsScenariosParams } from "@/api/models";

/** 场景枚举的后端整型值，顺序即词条后缀的下标（生成的模型只有 NUMBER_0…）。 */
export const ASSIGNMENT_SCENARIO = {
  NoAssignment: 0,
  ExcludedWithoutManual: 1,
  ManualOverridesRule: 2,
  ExpiringSoon: 3,
  RuleConflict: 4,
} as const;

export const ASSIGNMENT_SCENARIO_KEYS: Record<number, string> = {
  [ASSIGNMENT_SCENARIO.NoAssignment]: "App::AssignmentScenario:NoAssignment",
  [ASSIGNMENT_SCENARIO.ExcludedWithoutManual]: "App::AssignmentScenario:ExcludedWithoutManual",
  [ASSIGNMENT_SCENARIO.ManualOverridesRule]: "App::AssignmentScenario:ManualOverridesRule",
  [ASSIGNMENT_SCENARIO.ExpiringSoon]: "App::AssignmentScenario:ExpiringSoon",
  [ASSIGNMENT_SCENARIO.RuleConflict]: "App::AssignmentScenario:RuleConflict",
};

export interface ScenarioFilterValues {
  /** 空串表示还没选场景。 */
  scenario: string;
  departmentId: string;
  /** 只有「N 天内到期」用得上；无默认值，由用户填。 */
  expiringWithinDays: string;
}

export interface ScenarioQuery {
  /** 必填项齐了才发请求：缺天数就查到期，后端会拿到一个没有口径的区间。 */
  ready: boolean;
  params: GetApiAttendanceAssignmentsScenariosParams;
}

/** 「N 天内到期」的天数必须是正整数；其余场景不带这个参数。 */
export function scenarioNeedsDays(scenario: string): boolean {
  return scenario === String(ASSIGNMENT_SCENARIO.ExpiringSoon);
}

function parseDays(value: string): number | undefined {
  if (!/^\d+$/.test(value.trim())) return undefined;
  const days = Number(value.trim());
  return days > 0 ? days : undefined;
}

/** 筛选表单值 → 场景查询参数。空值一律不进请求参数（同 useAbpTable 的 pruneEmpty 口径）。 */
export function scenarioQueryParams(values: ScenarioFilterValues): ScenarioQuery {
  const params: GetApiAttendanceAssignmentsScenariosParams = {};
  if (values.scenario === "") return { ready: false, params };

  params.Scenario = Number(values.scenario) as GetApiAttendanceAssignmentsScenariosParams["Scenario"];
  if (values.departmentId !== "") params.DepartmentId = values.departmentId;

  if (!scenarioNeedsDays(values.scenario)) return { ready: true, params };

  const days = parseDays(values.expiringWithinDays);
  if (days === undefined) return { ready: false, params };
  params.ExpiringWithinDays = days;
  return { ready: true, params };
}
