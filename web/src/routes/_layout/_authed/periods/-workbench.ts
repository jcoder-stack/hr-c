import type {
  JcStackAttendanceCalculationEmployeeIssueSummaryDto as EmployeeIssueDto,
  JcStackAttendanceImportImportCoverageDto as ImportCoverageDto,
  JcStackAttendanceSettlementPeriodWorkbenchDtoIssueTypeCounts as IssueTypeCounts,
} from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";
import { toDateInput } from "@/components/attendance/time";
import {
  hasDateCoverage,
  isInPlaceUpdate,
  UPLOAD_KINDS,
} from "@/routes/_layout/_authed/imports/-imports";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

export type WorkbenchAction = "summarize" | "close" | "reopen" | "recalculate" | "import";

export interface WorkbenchPermissions {
  summarize: boolean;
  close: boolean;
  reopen: boolean;
  recalculate: boolean;
  import: boolean;
}

/** 状态决定动作，权限只做减法：封账后汇总/重算/导入/封账入口消失而不是灰显；
 *  未结束的周期不显示封账——这是纯日期比较，前端预判省一次注定失败的请求，其余拒绝理由交给后端。 */
export function workbenchActions(
  status: 0 | 1 | 2,
  hasEnded: boolean,
  perms: WorkbenchPermissions,
): WorkbenchAction[] {
  const closed = status === 1;
  const out: WorkbenchAction[] = [];
  if (!closed && perms.summarize) out.push("summarize");
  if (!closed && hasEnded && perms.close) out.push("close");
  if (closed && perms.reopen) out.push("reopen");
  if (!closed && perms.recalculate) out.push("recalculate");
  if (!closed && perms.import) out.push("import");
  return out;
}

/** 齐备度卡片只列还用得上的种类：当前入口在用的（UPLOAD_KINDS），
 *  或者虽然入口已隐藏、但这个周期确实导过（有批次）的历史种类；两者都不占的种类不占地方。 */
export function visibleCoverageRows(coverage: ImportCoverageDto[]): ImportCoverageDto[] {
  return coverage.filter(
    (item) => item.kind !== undefined && (UPLOAD_KINDS.includes(item.kind) || !!item.lastBatchId),
  );
}

/** 一个种类的齐备度。「有没有导过」一个布尔答不了：没导过（没有批次）、导了一半（覆盖区间没铺满周期）、
 *  齐了，是三回事。
 *
 *  企微花名册、离职记录、企微标签是就地更新的快照，没有覆盖区间，只能说最近何时同步过（`synced`）；
 *  HR 花名册同为就地更新，但按月导入、有覆盖区间，照区间判。有批次却没报区间的记 `imported`。 */
export type CoverageState = "missing" | "synced" | "imported" | "complete" | "gap";

export function coverageState(
  item: ImportCoverageDto,
  dateFrom: string,
  dateTo: string,
): CoverageState {
  if (!item.lastBatchId) return "missing";
  if (isInPlaceUpdate(item.kind) && !hasDateCoverage(item.kind)) return "synced";
  if (!item.coveredFrom || !item.coveredThrough) return "imported";
  const complete =
    toDateInput(item.coveredFrom) <= dateFrom && toDateInput(item.coveredThrough) >= dateTo;
  return complete ? "complete" : "gap";
}

/** 只供核对、不会让核算排不出班或用错数据的配置异常；没列在这里的（含后端新增的类）都按影响核算处理，宁可多提醒。 */
const SETUP_ISSUE_NOTICES = new Set([
  "AssignmentRuleMismatch",
  "NotInRoster",
  "RosterActiveNotInContacts",
  "ContactNotOnRoster",
  "IgnoredRuleName",
]);

/** 工作台只报会影响核算的配置异常，多的在前。 */
export function affectingSetupIssues(counts: Record<string, number | undefined>): {
  total: number;
  types: { type: string; count: number }[];
} {
  const types = Object.entries(counts)
    .map(([type, count]) => ({ type, count: count ?? 0 }))
    .filter((entry) => entry.count > 0 && !SETUP_ISSUE_NOTICES.has(entry.type))
    .sort((a, b) => b.count - a.count);
  return { total: types.reduce((sum, entry) => sum + entry.count, 0), types };
}

/** 终态（完成、部分失败、已放弃）停止轮询；未知状态按继续处理，宁可多轮几次也不要卡在进行中不刷新。 */
export function shouldKeepPolling(status: number | undefined): boolean {
  return status === undefined || status === 0 || status === 1;
}

/** 照后端 JcStack.Attendance.Domain.Shared 的 Calculation.RecalculationRunStatus 枚举成员抄。 */
export const RUN_STATUS_KEYS: Record<number, string> = {
  0: "App::RunStatus:Queued",
  1: "App::RunStatus:Running",
  2: "App::RunStatus:Completed",
  3: "App::RunStatus:CompletedWithErrors",
  4: "App::RunStatus:Abandoned",
};

export const RUN_STATUS_TONE: Record<number, Status> = {
  0: "neutral",
  1: "info",
  2: "success",
  3: "warning",
  4: "neutral",
};

/** 异常类型码表。顺序按分诊代价从重到轻：旷工要找人事核实，缺卡要找补卡单，迟到早退只需核分钟数，
 *  一行扫过去先看见的就是该开哪条线；旷工单独给 error，其余同为 warning。
 *
 *  `bit` 是筛选参数（`AttendanceIssueFlags` 位值）的值域，`name` 是巡检快照 `issueTypeCounts`
 *  的键（枚举成员名），`days` 取按人聚合摘要里对应的天数——三种口径共用这一份顺序与文案。
 *  `minutes` 是按时长计的类型的分钟合计，按人视图显示它而不是天数：天数只说明有几天命中，
 *  旷工 1 小时也记 1 天。 */
export const ISSUE_TYPES: {
  bit: number;
  name: keyof NonNullable<IssueTypeCounts>;
  key: string;
  tone: Status;
  days: (row: EmployeeIssueDto) => number | undefined;
  minutes?: (row: EmployeeIssueDto) => number | undefined;
}[] = [
  {
    bit: ISSUE_FLAG.Absent,
    name: "Absent",
    key: "App::IssueFlag:Absent",
    tone: "error",
    days: (r) => r.absentDays,
    minutes: (r) => r.absentMinutes,
  },
  {
    bit: ISSUE_FLAG.ShiftMismatch,
    name: "ShiftMismatch",
    key: "App::IssueFlag:ShiftMismatch",
    tone: "error",
    days: (r) => r.shiftMismatchDays,
  },
  {
    bit: ISSUE_FLAG.MissingCheckIn,
    name: "MissingCheckIn",
    key: "App::IssueFlag:MissingCheckIn",
    tone: "warning",
    days: (r) => r.missingCheckInDays,
  },
  {
    bit: ISSUE_FLAG.MissingCheckOut,
    name: "MissingCheckOut",
    key: "App::IssueFlag:MissingCheckOut",
    tone: "warning",
    days: (r) => r.missingCheckOutDays,
  },
  {
    bit: ISSUE_FLAG.Late,
    name: "Late",
    key: "App::IssueFlag:Late",
    tone: "warning",
    days: (r) => r.lateDays,
    minutes: (r) => r.lateMinutes,
  },
  {
    bit: ISSUE_FLAG.EarlyLeave,
    name: "EarlyLeave",
    key: "App::IssueFlag:EarlyLeave",
    tone: "warning",
    days: (r) => r.earlyLeaveDays,
    minutes: (r) => r.earlyLeaveMinutes,
  },
];
