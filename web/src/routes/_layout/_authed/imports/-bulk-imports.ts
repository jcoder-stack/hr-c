import type {
  JcStackAttendanceImportBulkImportFileDto as BulkFile,
  JcStackAttendanceImportBulkImportItemDto as BulkItem,
  JcStackAttendanceImportBulkImportPeriodDto as BulkPeriod,
  JcStackAttendanceImportBulkImportTaskDto as BulkTask,
} from "@/api/models";
import { AbpApiError } from "@/api/mutator";
import type { Status } from "@/components/abp/table/status-badge";
import { IMPORT_KIND } from "./-imports";
import { shouldKeepPolling } from "@/routes/_layout/_authed/periods/-workbench";

export type { BulkFile, BulkItem, BulkPeriod, BulkTask };

/** 与后端 AttendanceConsts 同值：前端先挡一遍，免得 60 MB 的请求在网关被 413 拦成一张 HTML 页。 */
export const MAX_IMPORT_FILE_BYTES = 20 * 1024 * 1024;
export const MAX_BULK_IMPORT_BYTES = 60 * 1024 * 1024;
export const MAX_BULK_IMPORT_FILES = 20;

/** 照后端 Domain.Shared/Import/BulkImportEnums.cs 抄（生成的枚举只有 NUMBER_n，没有成员名）。 */
export const BULK_STATUS = {
  Previewing: 0,
  AwaitingConfirmation: 1,
  Importing: 2,
  WaitingForJobs: 3,
  Recalculating: 4,
  Completed: 5,
  Stopped: 6,
  Discarded: 7,
} as const;
const TERMINAL = new Set<number>([BULK_STATUS.Completed, BULK_STATUS.Stopped, BULK_STATUS.Discarded]);

export const BULK_STATUS_KEYS: Record<number, string> = {
  0: "App::BulkImport:Status:Previewing",
  1: "App::BulkImport:Status:AwaitingConfirmation",
  2: "App::BulkImport:Status:Importing",
  3: "App::BulkImport:Status:WaitingForJobs",
  4: "App::BulkImport:Status:Recalculating",
  5: "App::BulkImport:Status:Completed",
  6: "App::BulkImport:Status:Stopped",
  7: "App::BulkImport:Status:Discarded",
};
export const BULK_STATUS_TONE: Record<number, Status> = {
  0: "info",
  1: "warning",
  2: "info",
  3: "info",
  4: "info",
  5: "success",
  6: "error",
  7: "neutral",
};
export const BULK_SOURCE_KEYS: Record<number, string> = {
  0: "App::BulkImport:Source:Ui",
  1: "App::BulkImport:Source:Directory",
  2: "App::BulkImport:Source:Mcp",
};
export const RECOGNITION_KEYS: Record<number, string> = {
  0: "App::BulkImport:Recognition:Unreadable",
  1: "App::BulkImport:Recognition:Duplicate",
  2: "App::BulkImport:Recognition:Recognized",
  3: "App::BulkImport:Recognition:RetiredKind",
  4: "App::BulkImport:Recognition:Incomplete",
  5: "App::BulkImport:Recognition:Unrecognized",
};
export const ITEM_OUTCOME_KEYS: Record<number, string> = {
  0: "App::BulkImport:Outcome:Pending",
  1: "App::BulkImport:Outcome:Imported",
  2: "App::BulkImport:Outcome:Failed",
  3: "App::BulkImport:Outcome:NotRunStopped",
  4: "App::BulkImport:Outcome:Excluded",
};
export const PERIOD_SKIP_KEYS: Record<number, string> = {
  1: "App::BulkImport:Skip:Closed",
  2: "App::BulkImport:Skip:NotStarted",
  3: "App::BulkImport:Skip:FileFailed",
  4: "App::BulkImport:Skip:NotSelected",
  5: "App::BulkImport:Skip:StartFailed",
};

const PERIOD_SKIP_CLOSED = 1;
const PERIOD_SKIP_NOT_STARTED = 2;
export const PERIOD_SKIP_NOT_SELECTED = 4;

/** 所属月份（yyyy-MM-dd）对应的周期编码：周期以开始的那个月命名。 */
export function monthPeriodCode(month: string | null | undefined): string | null {
  return month ? month.slice(0, 7) : null;
}

/** 勾选与取消勾选，结果排序去重，与后端保存的顺序一致。 */
export function togglePeriod(selected: readonly string[], code: string, checked: boolean): string[] {
  const rest = selected.filter((c) => c !== code);
  return (checked ? [...rest, code] : rest).sort();
}

/** 更改所属月份时：旧月份那一期勾着就换成新月份那一期，其余勾选不动。服务端按原样保存，不会自己换。 */
export function replaceMonthPeriod(
  selected: readonly string[],
  oldMonth: string | null | undefined,
  newMonth: string | null | undefined,
): string[] {
  const oldCode = monthPeriodCode(oldMonth);
  const newCode = monthPeriodCode(newMonth);
  if (!oldCode || oldCode === newCode || !selected.includes(oldCode)) return [...selected];
  const rest = selected.filter((c) => c !== oldCode);
  return newCode ? togglePeriod(rest, newCode, true) : rest;
}

/** 把异步任务排成一条队，前一个结束（成功或失败）后下一个才开始；任务在轮到它时才读取最新状态。
 *  勾选、改月份与开始导入都走这条队而不是 mutation scope：连点的请求在轮到时各自读最新草稿，可以合并，
 *  后排的任务不会越过前面的。 */
export function createSerialQueue() {
  let tail: Promise<unknown> = Promise.resolve();
  let pending = 0;
  return {
    enqueue<T>(job: () => Promise<T>): Promise<T> {
      pending++;
      const run = tail.then(job).finally(() => {
        pending--;
      });
      tail = run.catch(() => {});
      return run;
    },
    /** 没有排队中或进行中的任务。 */
    isIdle: () => pending === 0,
  };
}

/** 记录队列里有没有任务失败过：后排的任务轮到时看一眼，前面的没成功就不再往下走（开始导入据此不发出）。 */
export function createFailureMark() {
  let failed = false;
  return {
    /** 包一个任务：它失败时留下标记，错误照常抛出。 */
    track<T>(job: () => Promise<T>): () => Promise<T> {
      return () =>
        job().catch((error: unknown) => {
          failed = true;
          throw error;
        });
    },
    hasFailed: () => failed,
    reset: () => {
      failed = false;
    },
  };
}

/** 预估分三组：能勾的期、已封账的期、尚未开始的期；后两组只显示说明，不给勾选框。 */
export function periodChoices(estimated: readonly BulkPeriod[]) {
  return {
    selectable: estimated.filter((p) => !p.skip),
    closed: estimated.filter((p) => p.skip === PERIOD_SKIP_CLOSED).map((p) => p.periodCode ?? ""),
    notStarted: estimated.filter((p) => p.skip === PERIOD_SKIP_NOT_STARTED).map((p) => p.periodCode ?? ""),
  };
}

export const BLOCKER_KEYS: Record<number, string> = {
  0: "App::BulkImport:Blocker:NothingToImport",
  1: "App::BulkImport:Blocker:MultipleRosters",
  2: "App::BulkImport:Blocker:MonthMissing",
  3: "App::BulkImport:Blocker:RosterPreviewFailed",
  4: "App::BulkImport:Blocker:RosterNeverImported",
};

export interface PrefilteredFiles {
  accepted: File[];
  ignoredLockFiles: number;
  rejected: { file: File; reason: "notXlsx" | "tooLarge" }[];
  totalTooLarge: boolean;
  tooMany: boolean;
}

export function prefilterFiles(files: readonly File[]): PrefilteredFiles {
  const accepted: File[] = [];
  const rejected: PrefilteredFiles["rejected"] = [];
  let ignoredLockFiles = 0;
  for (const f of files) {
    // Office 打开文件时留下的锁文件，不是数据
    if (f.name.startsWith("~$")) {
      ignoredLockFiles++;
      continue;
    }
    if (!f.name.toLowerCase().match(/\.xlsx?$/)) rejected.push({ file: f, reason: "notXlsx" });
    else if (f.size > MAX_IMPORT_FILE_BYTES) rejected.push({ file: f, reason: "tooLarge" });
    else accepted.push(f);
  }
  const total = accepted.reduce((sum, f) => sum + f.size, 0);
  return {
    accepted,
    ignoredLockFiles,
    rejected,
    totalTooLarge: total > MAX_BULK_IMPORT_BYTES,
    tooMany: accepted.length > MAX_BULK_IMPORT_FILES,
  };
}

/** 与后端 ImportKindExtensions.AffectsCalculation 同口径：一线文员表、加班机刷卡表只入库，不进核算。 */
export function affectsCalculation(kind: number | undefined): boolean {
  return kind !== IMPORT_KIND.FrontlineSheet && kind !== IMPORT_KIND.OvertimeMachine;
}

/** 有任一未排除的项会进核算，才需要选重算周期。 */
export function needsRecalculation(items: ReadonlyArray<{ kind?: number; excluded?: boolean }>): boolean {
  return items.some((i) => !i.excluded && affectsCalculation(i.kind));
}

/** 提交被挡时的提示：一个能用的文件都没有是「请选择文件」；有文件但清单里有标红项（或超限）是「先移除标红的」。 */
export function uploadProblemKey(p: PrefilteredFiles): string | null {
  if (p.accepted.length === 0) return "App::BulkImport:NoFiles";
  if (p.rejected.length > 0 || p.totalTooLarge || p.tooMany) return "App::BulkImport:RemoveRejectedFiles";
  return null;
}


/** 每月例行是月初导上个月：默认填租户「今天」的上一个自然月。入参是租户时区下的 ISO 日期，不在这里取当前时间。 */
export function defaultBulkMonth(todayIso: string): string {
  const [y, m] = todayIso.split("-").map(Number);
  const prevYear = m === 1 ? y - 1 : y;
  const prevMonth = m === 1 ? 12 : m - 1;
  return `${prevYear}-${String(prevMonth).padStart(2, "0")}-01`;
}

export interface ItemRow {
  file: BulkFile;
  item: BulkItem | null;
}

/** 预览与执行表的行：按执行顺序排，同一文件的几项挨在一起，没有导入项的文件（未识别、重复等）排最后。 */
export function previewRows(task: BulkTask): ItemRow[] {
  const files = [...(task.files ?? [])];
  const firstOrder = (f: BulkFile) =>
    Math.min(...(f.items ?? []).map((i) => i.executionOrder ?? Number.MAX_SAFE_INTEGER), Number.MAX_SAFE_INTEGER);
  files.sort((a, b) => firstOrder(a) - firstOrder(b) || (a.uploadIndex ?? 0) - (b.uploadIndex ?? 0));
  return files.flatMap((f): ItemRow[] => {
    const items = [...(f.items ?? [])].sort((a, b) => (a.executionOrder ?? 0) - (b.executionOrder ?? 0));
    return items.length === 0 ? [{ file: f, item: null }] : items.map((item) => ({ file: f, item }));
  });
}

function allItems(task: BulkTask): BulkItem[] {
  return (task.files ?? []).flatMap((f) => f.items ?? []);
}

/** 移出的导入项不算进度：它们不会被执行。 */
export function stepProgress(task: BulkTask) {
  const items = allItems(task).filter((i) => !i.excluded);
  const runs = (task.periods ?? []).filter((p) => p.runId);
  return {
    imported: items.filter((i) => (i.outcome ?? 0) !== 0).length,
    items: items.length,
    runsSettled: runs.filter((p) => !shouldKeepPolling(p.runStatus)).length,
    runs: runs.length,
  };
}

const OUTCOME_EXCLUDED = 4;
const OUTCOME_NOT_RUN_STOPPED = 3;
const SKIP_START_FAILED = 5;
/** 照后端 AttendanceErrorCodes.BulkImportWaitTimeout：等后台作业超时，未能发起重算。 */
const WAIT_TIMEOUT_ERROR_CODE = "Attendance:010418";

export type StepState = "done" | "current" | "upcoming" | "failed" | "skipped";

/** 步骤条三步的状态。停止时导入步骤标失败、后面的步骤标跳过；因文件失败没发起核算的已完成任务，等待与核算都标跳过；
 *  已完成（或放弃）但还有重算在跑，核算步骤仍是当前步；
 *  有周期没能发起重算时，核算步骤标失败（跑完才标，不打勾）。 */
export function stepStates(task: BulkTask): { import: StepState; wait: StepState; recalculate: StepState } {
  const status = task.status ?? 0;
  switch (status) {
    case BULK_STATUS.Importing:
      return { import: "current", wait: "upcoming", recalculate: "upcoming" };
    case BULK_STATUS.WaitingForJobs:
      return { import: "done", wait: "current", recalculate: "upcoming" };
    case BULK_STATUS.Recalculating:
      return { import: "done", wait: "done", recalculate: "current" };
    case BULK_STATUS.Stopped:
      return { import: "failed", wait: "skipped", recalculate: "skipped" };
    default: {
      const periods = task.periods ?? [];
      const runs = periods.filter((p) => p.runId);
      // 有周期没能发起重算：核算不能打勾，免得 HR 读成「全部重算过了」
      const startFailed = periods.some((p) => p.skip === SKIP_START_FAILED);
      if (runs.length === 0) {
        // 已完成但没发起过重算：因文件失败等原因跳过（stopReason 有值），否则是没有周期需要重算
        if (task.stopReason) return { import: "done", wait: "skipped", recalculate: "skipped" };
        if (startFailed) return { import: "done", wait: "done", recalculate: "failed" };
        const skipped = status === BULK_STATUS.Discarded;
        return skipped
          ? { import: "done", wait: "skipped", recalculate: "skipped" }
          : { import: "done", wait: "done", recalculate: "done" };
      }
      const active = runs.some((p) => shouldKeepPolling(p.runStatus));
      return { import: "done", wait: "done", recalculate: active ? "current" : startFailed ? "failed" : "done" };
    }
  }
}

/** 放弃的任务有两种：预览阶段放弃，什么都没导入；导入之后放弃自动核算，数据已经落了，要看执行视图。 */
export function discardedShowsExecution(task: BulkTask): boolean {
  return allItems(task).some((i) => !i.excluded && (i.outcome ?? 0) !== 0);
}

/** 既没有重算也没有跳过原因的周期：还在排队时是「等待发起」，放弃自动核算后是「未发起」，其余状态不显示。 */
export function periodPendingKey(task: Pick<BulkTask, "status">, period: Pick<BulkPeriod, "runId" | "skip">): string | null {
  if (period.runId || period.skip) return null;
  switch (task.status) {
    case BULK_STATUS.WaitingForJobs:
    case BULK_STATUS.Recalculating:
      return "App::BulkImport:PeriodWaiting";
    case BULK_STATUS.Discarded:
      return "App::BulkImport:PeriodNotStartedDiscarded";
    default:
      return null;
  }
}

/** 多项文件的整文件移出 / 恢复：只要还有一项没移出就是「移出整个文件」，全部已移出才是「恢复整个文件」。
 *  itemIds 只含需要改动的项，已经是目标状态的不再请求。单项文件没有整文件操作（返回 null）。 */
export function fileToggle(file: BulkFile): { excluded: boolean; itemIds: string[] } | null {
  const items = file.items ?? [];
  if (items.length < 2) return null;
  const excluded = items.some((i) => !i.excluded);
  return {
    excluded,
    itemIds: items.filter((i) => !!i.excluded !== excluded && i.id).map((i) => i.id!),
  };
}

/** 移出以 excluded 为准，不看 outcome：移出的项即使 outcome 残留了别的值，也不该显示成已导入。 */
export function itemOutcomeKey(item: Pick<BulkItem, "excluded" | "outcome">): string {
  return ITEM_OUTCOME_KEYS[item.excluded ? OUTCOME_EXCLUDED : (item.outcome ?? 0)];
}

/** 已移出、因停止未执行、没有落批次的项没有计数可显示（显示「—」，而不是 0）。 */
export function itemCountsShown(item: Pick<BulkItem, "excluded" | "outcome" | "batch">): boolean {
  return !item.excluded && item.outcome !== OUTCOME_NOT_RUN_STOPPED && !!item.batch?.id;
}

/** 一个周期被跳过时要显示的文案键。发起失败只在错误码是等待超时时才补充原因，其余错误码不外露。 */
export function periodSkipKeys(period: Pick<BulkPeriod, "skip" | "errorCode">): string[] {
  if (!period.skip) return [];
  const keys = [PERIOD_SKIP_KEYS[period.skip]];
  if (period.skip === SKIP_START_FAILED && period.errorCode === WAIT_TIMEOUT_ERROR_CODE) {
    keys.push("App::BulkImport:WaitTimedOut");
  }
  return keys;
}

/** 等 HR 确认时不轮询：每个操作的 mutation 都返回最新 DTO 并写回缓存。完成后还要等重算跑完才停。 */
export function shouldPollTask(task: BulkTask | undefined): boolean {
  if (task === undefined) return true;
  const status = task.status ?? 0;
  if (status === BULK_STATUS.AwaitingConfirmation) return false;
  if (!TERMINAL.has(status)) return true;
  return (task.periods ?? []).some((p) => p.runId && shouldKeepPolling(p.runStatus));
}

/** HR 选错月份最常见的样子：打卡数据集中在另一个月。只看没移出的打卡项。 */
export function monthMismatch(task: BulkTask): string | null {
  const chosen = task.month?.slice(0, 7);
  const months = allItems(task)
    .filter((i) => i.kind === 0 && !i.excluded && i.dominantMonth)
    .map((i) => i.dominantMonth!.slice(0, 7));
  const other = months.find((m) => m !== chosen);
  return chosen && other ? other : null;
}

const ERROR_ALREADY_ACTIVE = "Attendance:010413";
const ERROR_INVALID_STATE = "Attendance:010414";
const HTTP_CONFLICT = 409;

export type BulkMutationErrorAction = "openExisting" | "refresh" | "toast";

/** 后端因「状态已经往前走了」而拒绝的动作不是故障：已有进行中的任务就打开它，任务状态过期（含并发冲突）就静默重取；其余照常报错。 */
export function bulkMutationErrorAction(error: unknown): BulkMutationErrorAction {
  if (!(error instanceof AbpApiError)) return "toast";
  const code = (error.body as { error?: { code?: string | null } } | undefined)?.error?.code;
  if (code === ERROR_ALREADY_ACTIVE) return "openExisting";
  if (code === ERROR_INVALID_STATE || error.status === HTTP_CONFLICT) return "refresh";
  return "toast";
}

/** 「已有进行中任务」的拒绝会带上那个任务的 Id（ABP 异常 Data 的键保持后端写法，兼容首字母大小写）。 */
export function existingTaskId(error: unknown): string | null {
  if (!(error instanceof AbpApiError)) return null;
  const data = (error.body as { error?: { data?: Record<string, unknown> | null } } | undefined)?.error?.data;
  const id = data?.Id ?? data?.id;
  return typeof id === "string" && id !== "" ? id : null;
}

/** 同一任务上的所有操作共用一个 scope，TanStack Query 会让它们排队依次执行，免得两个请求在后端抢同一行。 */
export function bulkTaskScope(taskId: string) {
  return { mutation: { scope: { id: `bulk-import-task:${taskId}` } } };
}
