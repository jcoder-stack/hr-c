export interface GroupComparison {
  wecom: { name: string; unknown: boolean } | null;
  roster: { name: string } | { unmatched: true; raw?: string } | null;
  assigned: { name: string; source?: number } | null;
  /** 三方里有值的几方指向的考勤组不一致；企微规则名不认识、花名册未匹配都算不一致。 */
  mismatch: boolean;
}

/**
 * 对照企微规则、花名册与系统分配三方各自指向的考勤组。
 * 判定只看能定位到具体考勤组的一方：企微有规则名但解析不出 id、花名册未匹配，
 * 都算「这一方有观点但对不上」，一并计入不一致，而不是当作缺席跳过。
 */
export function compareDayGroups(day: {
  weComRuleName?: string | null;
  weComRuleGroupId?: string | null;
  rosterGroupId?: string | null;
  rosterGroupName?: string | null;
  rosterGroupUnmatched?: boolean;
  rosterGroupRawName?: string | null;
  assignedGroupId?: string | null;
  assignedGroupName?: string | null;
  assignedSource?: number | null;
}): GroupComparison {
  const wecom = day.weComRuleName
    ? { name: day.weComRuleName, unknown: !day.weComRuleGroupId }
    : null;
  const roster = day.rosterGroupUnmatched
    ? { unmatched: true as const, raw: day.rosterGroupRawName ?? undefined }
    : day.rosterGroupId
      ? { name: day.rosterGroupName ?? day.rosterGroupId }
      : null;
  const assigned = day.assignedGroupId
    ? { name: day.assignedGroupName ?? day.assignedGroupId, source: day.assignedSource ?? undefined }
    : null;

  const ids = [day.weComRuleGroupId, day.rosterGroupId, day.assignedGroupId].filter(
    (id): id is string => Boolean(id),
  );

  // 企微规则名不认识、花名册未匹配，各自单独就是不一致——不需要凑到第二方才成立：
  // HR 看到「有一方说不清楚」本身就该去核实，不该等另一方也报出不同的组才提示。
  const mismatch =
    (wecom?.unknown ?? false) ||
    Boolean(day.rosterGroupUnmatched) ||
    (ids.length >= 2 && new Set(ids).size > 1);

  return { wecom, roster, assigned, mismatch };
}
