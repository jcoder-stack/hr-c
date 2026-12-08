import type { JcStackAttendanceSettlementSetupIssueDto as SetupIssueDto } from "@/api/models";
import { ASSIGNMENT_SOURCE } from "@/routes/_layout/_authed/assignments/-assignment-form";

/** 照 src/api/models/jcStackAttendanceSettlementSetupIssueType.ts 的实际成员抄，
 *  对应关系见后端 JcStack.Attendance.Settlement.SetupIssueType。 */
export const SETUP_ISSUE_TYPE_KEYS: Record<number, string> = {
  0: "App::SetupIssueType:NoAssignment",
  1: "App::SetupIssueType:UnknownRuleName",
  2: "App::SetupIssueType:AssignmentGap",
  3: "App::SetupIssueType:NoSchedule",
  4: "App::SetupIssueType:ScheduleBlocked",
  5: "App::SetupIssueType:ScheduleStale",
  6: "App::SetupIssueType:AssignmentRuleMismatch",
  7: "App::SetupIssueType:RuleConflict",
  8: "App::SetupIssueType:LeftWithoutLeaveDate",
  9: "App::SetupIssueType:RosterGroupUnmatched",
  10: "App::SetupIssueType:NotInRoster",
  11: "App::SetupIssueType:UnboundAccountSkipped",
  12: "App::SetupIssueType:PunchAfterLeave",
  13: "App::SetupIssueType:RosterActiveNotInContacts",
  14: "App::SetupIssueType:ContactNotOnRoster",
  15: "App::SetupIssueType:IgnoredRuleName",
  16: "App::SetupIssueType:LeaveToConfirm",
};

/** 离职待确认：`gapFrom` 是暂定离职日期，`gapTo` 是发现日。 */
export const LEAVE_TO_CONFIRM = 16;

/** 规则冲突：部门规则与标签规则共用同一判定，`conflictingRules` 装着涉事的全部规则。 */
export const RULE_CONFLICT = 7;

/** 姓名与工号按简体中文排序：默认 locale 下 CJK 按码位排（乙 U+4E59 在 甲 U+7532 之前），
 *  HR 拿到的名单顺序就不是他们习惯的拼音序。工号是数字字符串，`numeric` 让 "9" 排在 "10" 前面，
 *  否则按码位比较会把 "10" 排在 "9" 前。 */
const collator = new Intl.Collator("zh-Hans", { numeric: true });

/** 后端按类型排序会把同一个人同一个月的「缺排班」与「排班被挡」分到列表两端，HR 看不出是同一天造成的；
 *  这里改成先按人再按类型，同人的行紧挨着，类型内再按起始日。 */
export function sortSetupIssues(items: SetupIssueDto[]): SetupIssueDto[] {
  return [...items].sort(
    (a, b) =>
      collator.compare(a.employeeNo ?? "", b.employeeNo ?? "") ||
      collator.compare(a.employeeName ?? "", b.employeeName ?? "") ||
      (a.type ?? 0) - (b.type ?? 0) ||
      (a.gapFrom ?? "").localeCompare(b.gapFrom ?? ""),
  );
}

/** 错误码文案在后端 Attendance 资源里，键就是错误码本身（如 `Attendance:010203`）；
 *  前端不维护第二份码表。 */
export function errorCodeLocalizationKey(code: string): string {
  return `Attendance::${code}`;
}

/**
 * 「同样冲突的还有 n 人」：规则冲突分组的粒度是「涉事规则 Id 的集合」，不是「涉事规则数」——
 * 两人各撞上 3 条规则但不是同一批规则，不该算同一组。`rows` 必须是端点返回的完整结果集（切页
 * 之前），不能只传当前页：配置巡检端点本就不分页一次性返回全量，切完页再统计会把「还有 n 人」
 * 里落在别的页上的人漏掉。
 */
export function sameConflictCount(rows: SetupIssueDto[], row: SetupIssueDto): number {
  if (!row.employeeId) return 0;
  const ids = new Set((row.conflictingRules ?? []).map((rule) => rule.ruleId).filter(Boolean));
  if (ids.size === 0) return 0;
  // 按人去重：同一人的冲突可能被断开成几段各成一行，数行会把一个人算成几个
  const people = new Set<string>();
  for (const other of rows) {
    if (!other.employeeId || other.employeeId === row.employeeId) continue;
    const otherIds = new Set((other.conflictingRules ?? []).map((rule) => rule.ruleId).filter(Boolean));
    if (otherIds.size === ids.size && [...ids].every((id) => otherIds.has(id))) people.add(other.employeeId);
  }
  return people.size;
}

/** 巡检行的「谁」：有员工显示姓名与工号；没有员工（企微账号未绑定）显示账号与看到过的姓名。 */
export function setupIssueSubject(row: {
  employeeId?: string | null;
  employeeName?: string | null;
  employeeNo?: string | null;
  weComAccount?: string | null;
  seenNames?: string[] | null;
}): { kind: "employee"; name: string; no?: string } | { kind: "account"; account: string; seenNames: string[] } | null {
  if (row.employeeId) {
    return { kind: "employee", name: row.employeeName ?? "", no: row.employeeNo ?? undefined };
  }
  if (row.weComAccount) {
    return { kind: "account", account: row.weComAccount, seenNames: row.seenNames ?? [] };
  }
  return null;
}

/** 「企微规则与系统分配不一致」行的处理提示词条：来源为花名册时以花名册为准、企微配错了；
 *  其他来源提示核对系统分配；来源为空时不给提示。 */
export function mismatchAdviceKey(assignedSource: number | null | undefined): string | undefined {
  if (assignedSource === null || assignedSource === undefined) return undefined;
  return assignedSource === ASSIGNMENT_SOURCE.Roster
    ? "App::SetupIssueMismatchRosterWins"
    : "App::SetupIssueMismatchCheckAssignment";
}

/** 「花名册考勤组找不到」行的原文说明：有原文给原文，没有原文说明已被后续花名册覆盖。 */
export function rosterGroupNameText(
  rosterGroupName: string | null | undefined,
): { raw: string } | { overwritten: true } {
  return rosterGroupName ? { raw: rosterGroupName } : { overwritten: true };
}

/** 无员工绑定的行（类型 11，暂存账号）后端从不写打卡/申请这两个信号，值永远是「否/否」；
 *  照常渲染会误导 HR 以为已核实过没有考勤痕迹，因此这类行不显示信号。 */
export function showSetupIssueSignals(employeeId: string | null | undefined): boolean {
  return Boolean(employeeId);
}

/**
 * 每种配置异常的去处。
 *
 * 原因文案写得很清楚（「请为他创建考勤组分配，或调整分配规则让他落进去」），但整页没有任何一条路
 * 通向那两个页面——HR 读完知道该干什么，然后得自己去侧栏里找。
 *
 * 分配类带上员工：`/assignments` 已经支持 `?create=1&employeeId=…`，落地即打开新建抽屉并预填。
 * 不在当月花名册的到员工页并按工号（无则姓名）筛选，行菜单里有登记离职日期。
 * 排班与班次类只到页面——排班要先选部门与窗口，班次要先知道是哪个班次，带参数反而会把人送到
 * 一个猜错了的上下文里。
 */
export function issueTarget(row: Pick<SetupIssueDto, "type" | "employeeId" | "employeeNo" | "employeeName">) {
  const employeeId = row.employeeId ?? undefined;
  switch (row.type) {
    case 0: // 无分配
    case 2: // 分配有缺口
      return employeeId
        ? ({ to: "/assignments", search: { create: true, employeeId } } as const)
        : ({ to: "/assignments", search: {} } as const);
    case 1: // 企微规则名未登记：去对应表登记到考勤组或登记为忽略
    case 15: // 规则登记为忽略：要让这些天按它分配，得去对应表改登记
      return { to: "/rule-mappings", search: {} } as const;
    case 6: // 规则与分配不一致
      return { to: "/assignment-rules", search: {} } as const;
    case 3: // 未生成排班
    case 5: // 排班已过期
      return { to: "/schedules", search: {} } as const;
    case 4: // 排班被挡（班次的打卡窗口与相邻日重叠）
      return { to: "/shifts", search: {} } as const;
    case 8: // 离职无日期：离职日期只能从企微离职记录导入补齐
      return { to: "/imports", search: {} } as const;
    case 9: // 花名册考勤组找不到：去新建组或补别名
      return { to: "/attendance-groups", search: {} } as const;
    case 10:
    case 12:
    case LEAVE_TO_CONFIRM: {
      // 不在当月花名册 / 离职后仍有打卡 / 离职待确认：系统只报告，离职日期与打卡归属由 HR 判断，去员工页按人筛出来核对
      const filter = row.employeeNo || row.employeeName || undefined;
      return { to: "/employees", search: filter ? { filter } : {} } as const;
    }
    case 11: // 有暂存行未处理的账号
    case 13: // 花名册在职但通讯录里没有或没绑账号：绑定或补账号都在这个页面
    case 14: // 通讯录里有但对不上花名册：先看企微账号，决定绑定还是忽略
      return { to: "/wecom-accounts", search: {} } as const;
    default:
      return undefined;
  }
}
