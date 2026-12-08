import type { OvertimeRuleValue } from "@/routes/_layout/_authed/attendance-groups/-group-form";

/** 迟到 / 早退折旷工：宽限与步长都填了才有这条规则（表单校验保证要么都填要么都不填）。 */
export type AbsenceLadder = { on: false } | { on: true; grace: number; step: number };

export function absenceLadder(grace: number, step: number): AbsenceLadder {
  if (Number.isNaN(grace) || Number.isNaN(step)) return { on: false };
  return { on: true, grace, step };
}

export type OvertimeDigest =
  | { kind: "off" }
  | { kind: "same"; rule: OvertimeRuleValue }
  | { kind: "differ" };

function sameRule(a: OvertimeRuleValue, b: OvertimeRuleValue): boolean {
  const num = (x: number, y: number) => Object.is(x, y);
  return (
    a.compensation === b.compensation &&
    num(a.multiplier, b.multiplier) &&
    a.roundingMinutes === b.roundingMinutes &&
    // 不取整时取整方式不参与计算，也不提交，两边写了什么都算相同
    (a.roundingMinutes === "0" || a.roundingMode === b.roundingMode) &&
    num(a.dailyCapMinutes, b.dailyCapMinutes) &&
    num(a.minimumMinutes, b.minimumMinutes) &&
    num(a.roundingToleranceMinutes, b.roundingToleranceMinutes)
  );
}

/** 查看态的加班读法：没开就一句「不统计」；三类日子规则一样就合并成一份，否则按三列对照。 */
export function overtimeDigest(enabled: boolean, rules: OvertimeRuleValue[]): OvertimeDigest {
  if (!enabled || rules.length === 0) return { kind: "off" };
  const [first, ...rest] = rules;
  return rest.every((rule) => sameRule(first, rule)) ? { kind: "same", rule: first } : { kind: "differ" };
}

/**
 * 排班预览格子里只放班次名：班次的短名常带着时段（「职能班 09:00-18:30」），
 * 一格一遍时段读起来全是重复，时段放进图例。剥完为空时保留原名。
 */
export function shiftCellName(name: string): string {
  const stripped = name.replace(/\s*\d{1,2}:\d{2}\s*[-–~～至].*$/, "").trim();
  return stripped === "" ? name : stripped;
}
