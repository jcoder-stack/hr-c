import type { JcStackAttendanceImportImportBatchDto } from "@/api/models";
import { IMPORT_BATCH_STATUS, IMPORT_KIND } from "@/routes/_layout/_authed/imports/-imports";

/** 文件从哪来：决定说明里写「去企微哪里导」还是「用 HR 现成的表」「下载模板」。 */
export type ImportSource = "wecom" | "hr" | "template" | "machine" | "clerk";

export interface ImportGuide {
  kind: number;
  source: ImportSource;
  /** 去哪拿这份文件。 */
  whereKey: string;
  /** 导入做什么、有什么限制；没有就为空。 */
  hintKey?: string;
  /** HR 现成的表与我们的模板照列读，列出后端认文件的依据；企微与打卡机的导出照原样导出即可，不列。 */
  listsColumns: boolean;
  /** 开了企微自动同步时每天会自己进来，文件只用来补漏。 */
  autoSynced: boolean;
}

const APPROVAL_WHERE = "App::ImportWhere:Approval";

/** 按 HR 月底准备文件的顺序：花名册先于一切，排班表先于打卡与审批，与批量导入的导入顺序一致。 */
export const IMPORT_GUIDES: readonly ImportGuide[] = [
  { kind: IMPORT_KIND.HrRoster, source: "hr", whereKey: "App::ImportWhere:HrRoster", hintKey: "App::ImportKindHint:HrRoster", listsColumns: true, autoSynced: false },
  { kind: IMPORT_KIND.Schedule, source: "template", whereKey: "App::ImportWhere:Schedule", hintKey: "App::ImportKindHint:Schedule", listsColumns: true, autoSynced: false },
  { kind: IMPORT_KIND.Punch, source: "wecom", whereKey: "App::ImportWhere:Punch", listsColumns: false, autoSynced: true },
  { kind: IMPORT_KIND.Leave, source: "wecom", whereKey: APPROVAL_WHERE, hintKey: "App::ImportExportRangeHint", listsColumns: false, autoSynced: true },
  { kind: IMPORT_KIND.Outing, source: "wecom", whereKey: APPROVAL_WHERE, hintKey: "App::ImportExportRangeHint", listsColumns: false, autoSynced: true },
  { kind: IMPORT_KIND.BusinessTrip, source: "wecom", whereKey: APPROVAL_WHERE, hintKey: "App::ImportExportRangeHint", listsColumns: false, autoSynced: true },
  { kind: IMPORT_KIND.Makeup, source: "wecom", whereKey: APPROVAL_WHERE, hintKey: "App::ImportExportRangeHint", listsColumns: false, autoSynced: true },
  { kind: IMPORT_KIND.Overtime, source: "hr", whereKey: "App::ImportWhere:Overtime", hintKey: "App::ImportKindHint:Overtime", listsColumns: true, autoSynced: false },
  { kind: IMPORT_KIND.OvertimeMachine, source: "machine", whereKey: "App::ImportWhere:OvertimeMachine", hintKey: "App::ImportKindHint:OvertimeMachine", listsColumns: false, autoSynced: false },
  { kind: IMPORT_KIND.FrontlineSheet, source: "clerk", whereKey: "App::ImportWhere:FrontlineSheet", hintKey: "App::ImportKindHint:FrontlineSheet", listsColumns: false, autoSynced: false },
];

export const IMPORT_SOURCE_KEYS: Record<ImportSource, string> = {
  wecom: "App::ImportSource:WeCom",
  hr: "App::ImportSource:Hr",
  template: "App::ImportSource:Template",
  machine: "App::ImportSource:Machine",
  clerk: "App::ImportSource:Clerk",
};

export function importGuide(kind: string | number | undefined): ImportGuide | undefined {
  return IMPORT_GUIDES.find((g) => String(g.kind) === String(kind ?? ""));
}

type Batch = Pick<
  JcStackAttendanceImportImportBatchDto,
  "kind" | "status" | "dryRun" | "periods"
>;

/** 导入报告页「下一步」：要做什么才进结果，以及哪些周期已封账不会再动。 */
export interface ImportNextStep {
  action: "recalculate" | "summarize" | "autoRecalculated" | "recalculateByOthers";
  openCodes: string[];
  closedCodes: string[];
}

/**
 * 打卡、四类审批、HR 花名册要重算才进日结果（重算完成会自动汇总）；加班申请与文员表只在汇总时现算，重新汇总即可；
 * 排班表逐个导入后系统已自动重算涉及的人，没有重算权限时要找有权限的人。试运行、失败、已撤回或不落到任何周期的批次没有下一步。
 */
export function importNextStep(batch: Batch, canRecalculate: boolean): ImportNextStep | null {
  if (batch.dryRun === true || batch.status !== IMPORT_BATCH_STATUS.Imported) return null;
  const periods = batch.periods ?? [];
  if (periods.length === 0) return null;
  const openCodes = periods.filter((p) => !p.isClosed).map((p) => p.code ?? "");
  const closedCodes = periods.filter((p) => p.isClosed).map((p) => p.code ?? "");
  const kind = Number(batch.kind);
  if (kind === IMPORT_KIND.Schedule)
    return { action: canRecalculate ? "autoRecalculated" : "recalculateByOthers", openCodes, closedCodes };
  if (kind === IMPORT_KIND.Overtime || kind === IMPORT_KIND.FrontlineSheet)
    return { action: "summarize", openCodes, closedCodes };
  return { action: "recalculate", openCodes, closedCodes };
}

/** 排班表导入或撤回之后的提示：后端只在这两处返回重算人数；不是排班表时为空。 */
export function scheduleRecalculationNotice(
  batch: Pick<JcStackAttendanceImportImportBatchDto, "recalculatingEmployees" | "recalculationNotPermitted">,
): { key: string; count?: number; tone: "success" | "warning" } | null {
  if (batch.recalculationNotPermitted === true)
    return { key: "App::ScheduleImport:NotRecalculated", tone: "warning" };
  const count = batch.recalculatingEmployees;
  if (count === null || count === undefined) return null;
  return count > 0
    ? { key: "App::ScheduleImport:Recalculating", count, tone: "success" }
    : { key: "App::ScheduleImport:AllFuture", tone: "success" };
}
