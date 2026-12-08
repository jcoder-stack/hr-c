import { z } from "zod";
import { getGetApiAttendancePeriodsCodeBulkExcuseExportUrl } from "@/api/endpoints/bulk-excuse/bulk-excuse";
import { getGetApiAttendancePeriodsCodeBulkMakeupExportUrl } from "@/api/endpoints/bulk-makeup/bulk-makeup";
import type { JcStackAttendanceCorrectionBulkMakeupCategory as BulkMakeupCategory } from "@/api/models";

// `/api/export` server route 的入参解析与上游查询串拼接。放在路由文件外，单测才不用把
// `createFileRoute` 一起拉进来。
// `code` 进了上游路径（导入模板走的是 ImportKind 数字），不限字符会让 `..` 之类把代理请求改指到别的端点。
// GUID 用 `z.guid()` 而不是 `z.uuid()`：ABP 的顺序 GUID 不守 RFC 4122 的变体位，
// 形如 `…-638b-…` 的真实主键会被 `z.uuid()` 判为非法，整个导出请求直接 400。
/** 筛选里的小时数，可带小数。 */
const HOURS = /^-?\d{1,6}(\.\d{1,6})?$/;

const searchSchema = z.object({
  kind: z.enum([
    "period",
    "issues",
    "setup-issues",
    "import-template",
    "corrections",
    "correction-attachment",
    "schedule-anomalies",
    "overtime-reviews",
    "frontline-workbench",
    "leave-chase",
    "department-sheets",
    "attendance-statistics",
    "overtime-machine",
    "bulk-makeup",
    "bulk-excuse",
  ]),
  code: z.string().regex(/^[A-Za-z0-9-]+$/),
  // 纠正附件的上游路径是 `{纠正 id}/attachments/{附件 id}`，比其余导出多一段；
  // 与 `code` 同样的字符白名单，`..` 之类改不了代理请求的去向。
  sub: z.string().regex(/^[A-Za-z0-9-]+$/).optional(),
  format: z.enum(["xlsx", "csv"]).optional(),
  departmentIds: z.array(z.guid()).optional(),
  includeSubDepartments: z.enum(["true", "false"]).optional(),
  attendanceGroupId: z.guid().optional(),
  // 个人考勤页的单人导出。schema 之外的键会被静默丢掉，漏了这一行导出的就是全员
  employeeId: z.guid().optional(),
  // 以下是核算异常导出的筛选，与异常清单同名同口径。异常清单的考勤组是多选，月报是单选，所以另起一个键。
  attendanceGroupIds: z.array(z.guid()).optional(),
  from: z.iso.date().optional(),
  to: z.iso.date().optional(),
  issueTypes: z.array(z.string().regex(/^\d+$/)).optional(),
  reviewed: z.enum(["true", "false"]).optional(),
  status: z.string().regex(/^\d+$/).optional(),
  // 加班核对导出的筛选，与列表同名同口径
  confirmed: z.enum(["true", "false"]).optional(),
  comparison: z.string().regex(/^\d+$/).optional(),
  threeWay: z.string().regex(/^\d+$/).optional(),
  decided: z.enum(["true"]).optional(),
  payType: z.string().regex(/^\d+$/).optional(),
  departmentId: z.guid().optional(),
  date: z.iso.date().optional(),
  keyword: z.string().max(100).optional(),
  byEmployee: z.enum(["true"]).optional(),
  pending: z.enum(["true"]).optional(),
  clerkMismatch: z.enum(["true"]).optional(),
  agreed: z.enum(["true"]).optional(),
  frontline: z.enum(["true"]).optional(),
  // 一线工作台的对比项（FrontlineCompareItems 位）
  compareItems: z.string().regex(/^\d+$/).optional(),
  // 部门考勤表只导其中几张时的工作表名；名字是 HR 起的或取自文员的文件名，只限长度
  names: z.array(z.string().min(1).max(31)).optional(),
  // 考勤统计导出：往前合计几个月、按部门名筛（部门名取自汇总行，只限长度）
  months: z.enum(["1", "2", "3"]).optional(),
  department: z.string().min(1).max(256).optional(),
  // 加班打卡导出：是否有异常与排序，其余筛选与上面同名；排序列由后端按白名单认
  hasIssue: z.enum(["true", "false"]).optional(),
  valid1Reached: z.enum(["true", "false"]).optional(),
  valid2Reached: z.enum(["true", "false"]).optional(),
  trendReached: z.enum(["true", "false"]).optional(),
  valid1HoursBelow: z.string().regex(HOURS).optional(),
  valid2HoursBelow: z.string().regex(HOURS).optional(),
  sorting: z.string().regex(/^[A-Za-z, ]+$/).max(200).optional(),
  // 批量补卡导出的缺卡分类（BulkMakeupCategory）
  categories: z.array(z.enum(["0", "1", "2", "3"])).optional(),
})
  // 缺 `sub` 的附件请求拼出来的上游路径会少一段，落到一个不存在的端点上；在这里挡住，回 400。
  .refine((value) => value.kind !== "correction-attachment" || value.sub !== undefined, {
    path: ["sub"],
  })
  // 加班打卡的上游不认周期号，缺了起止日期就成了没有区间的查询
  .refine((value) => value.kind !== "overtime-machine" || (value.from !== undefined && value.to !== undefined), {
    path: ["from"],
  })
  // 后端把空分类当成「全部」，链接丢了分类就会多导出别的类
  .refine((value) => value.kind !== "bulk-makeup" || (value.categories?.length ?? 0) > 0, {
    path: ["categories"],
  });

export type ExportSearch = z.infer<typeof searchSchema>;

/** 多选是重复键，`Object.fromEntries` 只留最后一个值，得单独用 `getAll` 取回整组。 */
export function parseExportSearch(url: URL): z.ZodSafeParseResult<ExportSearch> {
  const raw: Record<string, unknown> = Object.fromEntries(url.searchParams);
  for (const key of ["departmentIds", "attendanceGroupIds", "issueTypes", "names", "categories"]) {
    const values = url.searchParams.getAll(key);
    if (values.length > 0) raw[key] = values;
    else delete raw[key];
  }
  return searchSchema.safeParse(raw);
}

function periodQuery(search: ExportSearch): string {
  const query = new URLSearchParams();
  // 与客户端同样的约定：重复 `DepartmentIds=`，不带方括号。
  for (const id of search.departmentIds ?? []) query.append("DepartmentIds", id);
  if (search.includeSubDepartments !== undefined) {
    query.set("IncludeSubDepartments", search.includeSubDepartments);
  }
  if (search.attendanceGroupId !== undefined) {
    query.set("AttendanceGroupId", search.attendanceGroupId);
  }
  for (const id of search.attendanceGroupIds ?? []) query.append("AttendanceGroupIds", id);
  if (search.employeeId !== undefined) query.set("EmployeeId", search.employeeId);
  query.set("Format", search.format ?? "xlsx");
  return query.toString();
}

function issuesQuery(search: ExportSearch): string {
  const query = new URLSearchParams();
  if (search.from !== undefined) query.set("From", search.from);
  if (search.to !== undefined) query.set("To", search.to);
  for (const id of search.departmentIds ?? []) query.append("DepartmentIds", id);
  if (search.includeSubDepartments !== undefined) {
    query.set("IncludeSubDepartments", search.includeSubDepartments);
  }
  for (const id of search.attendanceGroupIds ?? []) query.append("AttendanceGroupIds", id);
  if (search.employeeId !== undefined) query.set("EmployeeId", search.employeeId);
  for (const type of search.issueTypes ?? []) query.append("IssueTypes", type);
  if (search.reviewed !== undefined) query.set("Reviewed", search.reviewed);
  if (search.status !== undefined) query.set("Status", search.status);
  return query.toString();
}

function overtimeReviewsQuery(search: ExportSearch): string {
  const query = new URLSearchParams();
  if (search.confirmed !== undefined) query.set("Confirmed", search.confirmed);
  if (search.comparison !== undefined) query.set("Comparison", search.comparison);
  if (search.payType !== undefined) query.set("PayType", search.payType);
  if (search.departmentId !== undefined) query.set("DepartmentId", search.departmentId);
  if (search.includeSubDepartments !== undefined) query.set("IncludeSubDepartments", search.includeSubDepartments);
  if (search.date !== undefined) query.set("Date", search.date);
  if (search.keyword !== undefined) query.set("Filter", search.keyword);
  if (search.byEmployee !== undefined) query.set("ByEmployee", search.byEmployee);
  if (search.pending !== undefined) query.set("Pending", search.pending);
  if (search.clerkMismatch !== undefined) query.set("ClerkMismatch", search.clerkMismatch);
  if (search.agreed !== undefined) query.set("Agreed", search.agreed);
  if (search.frontline !== undefined) query.set("Frontline", search.frontline);
  if (search.threeWay !== undefined) query.set("ThreeWay", search.threeWay);
  if (search.decided !== undefined) query.set("Decided", search.decided);
  return query.toString();
}

function overtimeMachineQuery(search: ExportSearch): string {
  const query = new URLSearchParams({ From: search.from ?? "", To: search.to ?? "" });
  if (search.departmentId !== undefined) query.set("DepartmentId", search.departmentId);
  if (search.attendanceGroupId !== undefined) query.set("AttendanceGroupId", search.attendanceGroupId);
  if (search.hasIssue !== undefined) query.set("HasIssue", search.hasIssue);
  if (search.valid1Reached !== undefined) query.set("Valid1Reached", search.valid1Reached);
  if (search.valid2Reached !== undefined) query.set("Valid2Reached", search.valid2Reached);
  if (search.trendReached !== undefined) query.set("TrendReached", search.trendReached);
  if (search.valid1HoursBelow !== undefined) query.set("Valid1HoursBelow", search.valid1HoursBelow);
  if (search.valid2HoursBelow !== undefined) query.set("Valid2HoursBelow", search.valid2HoursBelow);
  if (search.keyword !== undefined) query.set("Filter", search.keyword);
  if (search.sorting !== undefined) query.set("Sorting", search.sorting);
  return query.toString();
}

export function exportUpstreamPath(search: ExportSearch): string {
  const code = encodeURIComponent(search.code);
  switch (search.kind) {
    case "period":
      return `/api/attendance/periods/${code}/export?${periodQuery(search)}`;
    case "issues": {
      const query = issuesQuery(search);
      return `/api/attendance/periods/${code}/issues/export${query ? `?${query}` : ""}`;
    }
    case "setup-issues":
      return `/api/attendance/periods/${code}/setup-issues/export`;
    case "import-template":
      return `/api/attendance/imports/templates/${code}`;
    case "corrections":
      return `/api/attendance/corrections/export/${code}`;
    case "correction-attachment":
      return `/api/attendance/corrections/${code}/attachments/${encodeURIComponent(search.sub ?? "")}`;
    case "schedule-anomalies":
      return `/api/attendance/periods/${code}/schedule-anomalies/export`;
    case "overtime-reviews": {
      const query = overtimeReviewsQuery(search);
      return `/api/attendance/periods/${code}/overtime-reviews/export${query ? `?${query}` : ""}`;
    }
    case "department-sheets": {
      const query = new URLSearchParams();
      for (const name of search.names ?? []) query.append("Names", name);
      if (search.compareItems !== undefined) query.set("CompareItems", search.compareItems);
      const text = query.toString();
      return `/api/attendance/periods/${code}/department-sheets/export${text ? `?${text}` : ""}`;
    }
    case "attendance-statistics": {
      const query = new URLSearchParams({ Code: search.code });
      if (search.months !== undefined) query.set("Months", search.months);
      if (search.department !== undefined) query.set("Department", search.department);
      return `/api/attendance/statistics/export?${query.toString()}`;
    }
    case "overtime-machine":
      return `/api/attendance/overtime-machine/export?${overtimeMachineQuery(search)}`;
    case "bulk-makeup":
      // 数组参数照生成客户端的序列化（重复键），不在这里另拼一份
      return getGetApiAttendancePeriodsCodeBulkMakeupExportUrl(code, {
        Categories: (search.categories ?? []).map((category) => Number(category) as BulkMakeupCategory),
        AttendanceGroupIds: search.attendanceGroupIds,
      });
    case "bulk-excuse":
      return getGetApiAttendancePeriodsCodeBulkExcuseExportUrl(code, { AttendanceGroupIds: search.attendanceGroupIds });
    case "frontline-workbench":
    case "leave-chase": {
      const path = search.kind === "leave-chase" ? "frontline-workbench/leave-chase/export" : "frontline-workbench/export";
      return `/api/attendance/periods/${code}/${path}${search.compareItems ? `?compareItems=${search.compareItems}` : ""}`;
    }
  }
}

export function exportFallbackDisposition(search: ExportSearch): string {
  // 附件的真实文件名与类型只有后端知道，回落名不猜扩展名，免得把 PDF 存成 .csv。
  if (search.kind === "correction-attachment") {
    return `attachment; filename="${search.sub}"`;
  }
  const ext =
    search.kind === "period"
      ? (search.format ?? "xlsx")
      : search.kind === "import-template" ||
          search.kind === "issues" ||
          search.kind === "schedule-anomalies" ||
          search.kind === "overtime-reviews" ||
          search.kind === "frontline-workbench" ||
          search.kind === "leave-chase" ||
          search.kind === "department-sheets" ||
          search.kind === "attendance-statistics" ||
          search.kind === "overtime-machine" ||
          search.kind === "bulk-makeup" ||
          search.kind === "bulk-excuse"
        ? "xlsx"
        : "csv";
  return `attachment; filename="${search.code}-${search.kind}.${ext}"`;
}
