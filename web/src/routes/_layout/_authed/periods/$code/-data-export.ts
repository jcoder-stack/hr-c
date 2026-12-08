import {
  exportUrl,
  issueExportUrl,
  overtimeMachineExportUrl,
  overtimeReviewExportUrl,
  scheduleAnomalyExportUrl,
} from "@/components/attendance/download";
import { AttendancePermissions } from "@/permissions";
import { bulkExcuseExportUrl } from "@/routes/_layout/_authed/periods/$code/-bulk-excuse";
import { bulkMakeupExportUrl, BULK_MAKEUP_CATEGORIES } from "@/routes/_layout/_authed/periods/$code/-bulk-makeup";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

export type DataExportGroup = "report" | "frontline" | "makeup";

export interface DataExportRow {
  /** 同时是 `App::DataExport:Row:{key}` 词条的后缀。 */
  key: string;
  group: DataExportGroup;
  href: string;
  /** 下载前还能再选范围的行：月报打开原有的导出对话框，核算异常打开按类型导出。 */
  options?: "period" | "issues";
}

export const DATA_EXPORT_GROUPS: readonly DataExportGroup[] = ["report", "frontline", "makeup"];

export interface DataExportPeriod {
  code: string;
  dateFrom: string;
  dateTo: string;
  /** 一线对账的对比项（浏览器里记下的那份）；不给就不带，后端用默认。 */
  compareItems?: number;
}

/** 数据导出的行：每行是现有导出接口不加筛选的链接，按该接口的权限显示。 */
export function dataExportRows(can: (policy: string) => boolean, period: DataExportPeriod): DataExportRow[] {
  const { code, dateFrom, dateTo, compareItems } = period;
  const P = AttendancePermissions;
  // 对比项只影响一线对账的口径；没记过就不带，后端按默认。
  const compareHref = (kind: string) => {
    const params = new URLSearchParams({ kind, code });
    if (compareItems !== undefined) params.set("compareItems", String(compareItems));
    return `/api/export?${params.toString()}`;
  };
  const candidates: Array<DataExportRow & { policy: string }> = [
    { key: "period", group: "report", policy: P.Periods.Export, options: "period", href: exportUrl("period", code) },
    { key: "issues", group: "report", policy: P.Periods.Export, options: "issues", href: exportUrl("issues", code) },
    { key: "setup-issues", group: "report", policy: P.Periods.Export, href: exportUrl("setup-issues", code) },
    { key: "schedule-anomalies", group: "report", policy: P.Punches.Default, href: scheduleAnomalyExportUrl(code) },
    { key: "overtime-reviews", group: "report", policy: P.Periods.Default, href: overtimeReviewExportUrl(code, {}) },
    { key: "corrections", group: "report", policy: P.Corrections.Default, href: exportUrl("corrections", code) },
    {
      key: "frontline-workbench",
      group: "frontline",
      policy: P.Periods.Default,
      href: compareHref("frontline-workbench"),
    },
    { key: "leave-chase", group: "frontline", policy: P.Periods.Default, href: compareHref("leave-chase") },
    {
      key: "department-sheets",
      group: "frontline",
      policy: P.Periods.Export,
      href: compareHref("department-sheets"),
    },
    {
      key: "bulk-makeup",
      group: "makeup",
      policy: P.Calculation.Default,
      href: bulkMakeupExportUrl(code, BULK_MAKEUP_CATEGORIES, []) ?? "",
    },
    {
      key: "overtime-machine",
      group: "makeup",
      policy: P.FlexibleHours.Export,
      href: overtimeMachineExportUrl({ From: dateFrom, To: dateTo }),
    },
  ];
  return candidates
    .filter((row) => can(row.policy))
    .map(({ policy: _policy, ...row }) => row);
}

/** 核算异常按类型导出的选项。旷工、缺卡下载的是能填写后导回的处理表，其余是只读的分析表。 */
export type IssueExportType = "all" | "absent" | "missing" | "late" | "early-leave" | "shift-mismatch";

export interface IssueExportTarget {
  type: IssueExportType;
  /** 导回走哪套导入；只读的分析表为空。 */
  imports?: "bulk-excuse" | "bulk-makeup";
  href: string;
}

/** 能选的类型与各自下载的文件，按导出各自的权限过滤：分析表要导出权限，豁免表与补卡表要核算权限。 */
export function issueExportTargets(
  can: (policy: string) => boolean,
  code: string,
  attendanceGroupIds: readonly string[],
): IssueExportTarget[] {
  const P = AttendancePermissions;
  const analysis = (bits: number[]) =>
    issueExportUrl(code, {
      IssueTypes: bits.join(","),
      AttendanceGroupIds: attendanceGroupIds.join(","),
    });
  const candidates: Array<IssueExportTarget & { policy: string }> = [
    { type: "all", policy: P.Periods.Export, href: analysis([]) },
    {
      type: "absent",
      policy: P.Calculation.Default,
      imports: "bulk-excuse",
      href: bulkExcuseExportUrl(code, attendanceGroupIds),
    },
    {
      type: "missing",
      policy: P.Calculation.Default,
      imports: "bulk-makeup",
      href: bulkMakeupExportUrl(code, BULK_MAKEUP_CATEGORIES, attendanceGroupIds) ?? "",
    },
    { type: "late", policy: P.Periods.Export, href: analysis([ISSUE_FLAG.Late]) },
    { type: "early-leave", policy: P.Periods.Export, href: analysis([ISSUE_FLAG.EarlyLeave]) },
    { type: "shift-mismatch", policy: P.Periods.Export, href: analysis([ISSUE_FLAG.ShiftMismatch]) },
  ];
  return candidates.filter((target) => can(target.policy)).map(({ policy: _policy, ...target }) => target);
}
