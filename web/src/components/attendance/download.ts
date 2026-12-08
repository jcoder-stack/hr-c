import type { GetApiAttendanceOvertimeMachineParams } from "@/api/models";

// 导出入口的链接：交给 `/api/export` server route（FE-D14），按钮用 `<a href download>`，
// 浏览器原生下载才能带上后端给的文件名。
export type ExportKind =
  | "period"
  | "issues"
  | "setup-issues"
  | "import-template"
  | "corrections"
  | "correction-attachment"
  | "schedule-anomalies";

/** 月报导出的筛选范围。部门为空表示全部部门；考勤组为空表示不限。 */
export interface SummaryExportScope {
  format: "xlsx" | "csv";
  departmentIds?: string[];
  includeSubDepartments?: boolean;
  /** 多个考勤组取并集；为空表示不限。 */
  attendanceGroupIds?: string[];
  /** 只导出这一个员工（个人考勤页）。 */
  employeeId?: string;
}

export function exportUrl(kind: ExportKind, code: string, scope?: SummaryExportScope): string {
  const params = new URLSearchParams({ kind, code });
  if (scope) {
    params.set("format", scope.format);
    // 多个部门用重复键而不是 `departmentIds[]`：后端的模型绑定认重复键与带序号的键，
    // 方括号形式绑不上，会静默退化成「全部部门」。
    for (const id of scope.departmentIds ?? []) params.append("departmentIds", id);
    if (scope.includeSubDepartments !== undefined) {
      params.set("includeSubDepartments", scope.includeSubDepartments ? "true" : "false");
    }
    for (const id of scope.attendanceGroupIds ?? []) params.append("attendanceGroupIds", id);
    if (scope.employeeId) params.set("employeeId", scope.employeeId);
  }
  return `/api/export?${params.toString()}`;
}

/** 核算异常导出带上异常页当前已提交的筛选（查询表单的原始字符串值，即 `getListParams()`），
 *  与清单同一套键与三态写法（见 `issues.tsx` 的 `toIssueParams`）。
 *  按人视图的「复核状态」是人的口径（还有未复核 / 已全部复核），导出只认天的口径：
 *  「还有未复核」对应导出未复核的日子，正是这些人还要处理的；「已全部复核」只能对应已复核的日子，
 *  会多出部分复核者那几天，人的口径在逐日明细上表达不出来。
 *  关键字搜索不进导出：后端导出不认 `Filter`，带上也会被丢掉。 */
export function issueExportUrl(code: string, filters: Record<string, unknown>): string {
  const params = new URLSearchParams({ kind: "issues", code });
  const text = (key: string) => {
    const value = filters[key];
    return typeof value === "string" && value !== "" ? value : undefined;
  };
  const from = text("From");
  if (from) params.set("from", from);
  const to = text("To");
  if (to) params.set("to", to);
  for (const id of text("DepartmentIds")?.split(",") ?? []) params.append("departmentIds", id);
  // 清单留空表示含下级、"0" 只看本部门；导出的默认值同样是含下级，只在收窄时带上。
  if (text("IncludeSubDepartments") === "0") params.set("includeSubDepartments", "false");
  for (const id of text("AttendanceGroupIds")?.split(",") ?? []) params.append("attendanceGroupIds", id);
  const employeeId = text("EmployeeId");
  if (employeeId) params.set("employeeId", employeeId);
  for (const type of text("IssueTypes")?.split(",") ?? []) params.append("issueTypes", type);
  const reviewed = text("Reviewed");
  if (reviewed !== undefined) params.set("reviewed", reviewed === "1" ? "true" : "false");
  const status = text("Status");
  if (status !== undefined) params.set("status", status);
  return `/api/export?${params.toString()}`;
}

/** 纠正附件的上游路径要两个 id，比其余导出多一段；`sub` 是附件 id。 */
export function correctionAttachmentUrl(correctionId: string, attachmentId: string): string {
  const params = new URLSearchParams({
    kind: "correction-attachment",
    code: correctionId,
    sub: attachmentId,
  });
  return `/api/export?${params.toString()}`;
}

/** 排班异常导出：本周期到今天，四张 sheet。 */
export function scheduleAnomalyExportUrl(code: string): string {
  return `/api/export?${new URLSearchParams({ kind: "schedule-anomalies", code }).toString()}`;
}

/** 加班核对导出：按列表当前的筛选，不分页。 */
export function overtimeReviewExportUrl(
  code: string,
  filter: { confirmed?: boolean; pending?: boolean; clerkMismatch?: boolean; agreed?: boolean; frontline?: boolean; comparison?: number; payType?: number; departmentId?: string; includeSubDepartments?: boolean; date?: string; keyword?: string; byEmployee?: boolean; threeWay?: number; decided?: boolean },
): string {
  const params = new URLSearchParams({ kind: "overtime-reviews", code });
  if (filter.threeWay !== undefined) params.set("threeWay", String(filter.threeWay));
  if (filter.decided) params.set("decided", "true");
  if (filter.confirmed !== undefined) params.set("confirmed", String(filter.confirmed));
  if (filter.comparison !== undefined) params.set("comparison", String(filter.comparison));
  if (filter.payType !== undefined) params.set("payType", String(filter.payType));
  if (filter.departmentId) params.set("departmentId", filter.departmentId);
  if (filter.includeSubDepartments !== undefined) params.set("includeSubDepartments", String(filter.includeSubDepartments));
  if (filter.date) params.set("date", filter.date.slice(0, 10));
  if (filter.keyword) params.set("keyword", filter.keyword);
  if (filter.byEmployee) params.set("byEmployee", "true");
  if (filter.pending) params.set("pending", "true");
  if (filter.clerkMismatch) params.set("clerkMismatch", "true");
  if (filter.agreed) params.set("agreed", "true");
  if (filter.frontline) params.set("frontline", "true");
  return `/api/export?${params.toString()}`;
}

/** 一线工作台的导出：`summary` 是综合标签一人一行，`leave-chase` 是催补假单名单。 */
export function frontlineWorkbenchExportUrl(code: string, which: "summary" | "leave-chase", compareItems: number): string {
  const params = new URLSearchParams({ kind: which === "summary" ? "frontline-workbench" : "leave-chase", code, compareItems: String(compareItems) });
  return `/api/export?${params.toString()}`;
}

/** 部门考勤表：`names` 为空导全部，否则只导这几张。 */
export function departmentSheetsExportUrl(code: string, names: readonly string[], compareItems: number): string {
  const params = new URLSearchParams({ kind: "department-sheets", code, compareItems: String(compareItems) });
  for (const name of names) params.append("names", name);
  return `/api/export?${params.toString()}`;
}

/** 考勤统计导出：与页面同一组筛选（所选最后一个月、往前几个月、部门）。 */
export function attendanceStatisticsExportUrl(code: string, months: number, department: string | undefined): string {
  const params = new URLSearchParams({ kind: "attendance-statistics", code, months: String(months) });
  if (department) params.set("department", department);
  return `/api/export?${params.toString()}`;
}

/** 弹性时长导出：按列表当前的日期、筛选与排序，不分页。不属于哪个周期，`code` 只给文件起回落名。 */
export function overtimeMachineExportUrl(filter: GetApiAttendanceOvertimeMachineParams): string {
  const params = new URLSearchParams({ kind: "overtime-machine", code: "flexible-hours" });
  if (filter.From) params.set("from", filter.From);
  if (filter.To) params.set("to", filter.To);
  if (filter.DepartmentId) params.set("departmentId", filter.DepartmentId);
  if (filter.AttendanceGroupId) params.set("attendanceGroupId", filter.AttendanceGroupId);
  if (filter.HasIssue !== undefined) params.set("hasIssue", String(filter.HasIssue));
  if (filter.Valid1Reached !== undefined) params.set("valid1Reached", String(filter.Valid1Reached));
  if (filter.Valid2Reached !== undefined) params.set("valid2Reached", String(filter.Valid2Reached));
  if (filter.TrendReached !== undefined) params.set("trendReached", String(filter.TrendReached));
  if (filter.Valid1HoursBelow !== undefined) params.set("valid1HoursBelow", String(filter.Valid1HoursBelow));
  if (filter.Valid2HoursBelow !== undefined) params.set("valid2HoursBelow", String(filter.Valid2HoursBelow));
  if (filter.Filter) params.set("keyword", filter.Filter);
  if (filter.Sorting) params.set("sorting", filter.Sorting);
  return `/api/export?${params.toString()}`;
}
