/** 照后端 PeriodSyncBlock 的取值；生成的枚举成员名是 NUMBER_x，读不出语义。 */
export const PERIOD_SYNC_BLOCK = {
  None: 0,
  NotConfigured: 1,
  PeriodClosed: 2,
  BeforeSyncFrom: 3,
  PeriodNotStarted: 4,
} as const;

/** 照后端 SyncTrigger 的取值。 */
export const SYNC_TRIGGER = { Scheduled: 0, Manual: 1 } as const;

/** 照后端 SyncRunStatus 的取值。 */
export const RUN_STATUS = {
  Running: 0,
  Succeeded: 1,
  PartiallySucceeded: 2,
  Failed: 3,
  Queued: 4,
} as const;

const BLOCK_REASON_KEYS: Record<number, string> = {
  [PERIOD_SYNC_BLOCK.NotConfigured]: "App::WeComPeriodSyncBlock:NotConfigured",
  [PERIOD_SYNC_BLOCK.PeriodClosed]: "App::WeComPeriodSyncBlock:PeriodClosed",
  [PERIOD_SYNC_BLOCK.BeforeSyncFrom]: "App::WeComPeriodSyncBlock:BeforeSyncFrom",
  [PERIOD_SYNC_BLOCK.PeriodNotStarted]: "App::WeComPeriodSyncBlock:PeriodNotStarted",
};

export interface PeriodSyncStateLike {
  block?: number;
  active?: boolean;
  lastRun?: { runId?: string; status?: number; finishedAtUtc?: string | null } | null;
}

export interface PeriodSyncView {
  buttonDisabled: boolean;
  /** 按钮被挡时的原因词条键。 */
  reasonKey?: string;
  /** 同步进行中，需要定时重取状态。 */
  polling: boolean;
}

/** 状态还没取到时先挡住按钮，免得 HR 在不知道能不能同步时就点下去。 */
export function periodSyncView(state: PeriodSyncStateLike | undefined): PeriodSyncView {
  if (!state) return { buttonDisabled: true, polling: false };
  const polling = state.active === true;
  // active 是租户范围的：本周期没有进行中的运行，说明占着队列的是别处的同步
  const otherRunning = polling && !isActiveStatus(state.lastRun?.status);
  const reasonKey =
    BLOCK_REASON_KEYS[state.block ?? PERIOD_SYNC_BLOCK.None] ??
    (otherRunning ? "App::WeComPeriodSyncBlock:OtherRunning" : undefined);
  return {
    buttonDisabled: reasonKey !== undefined || polling,
    reasonKey,
    polling,
  };
}

function isActiveStatus(status: number | undefined): boolean {
  return status === RUN_STATUS.Queued || status === RUN_STATUS.Running;
}

function isTerminalStatus(status: number | undefined): boolean {
  return (
    status === RUN_STATUS.Succeeded ||
    status === RUN_STATUS.PartiallySucceeded ||
    status === RUN_STATUS.Failed
  );
}

/** 一次同步刚在两次轮询之间结束：此时要刷新工作台数据并提示结果。首次加载没有上一次状态，不算。 */
export function justFinished(
  previous: PeriodSyncStateLike | undefined,
  next: PeriodSyncStateLike | undefined,
): boolean {
  if (!previous || !next) return false;
  if (previous.active === true && next.active !== true) return true;
  return isActiveStatus(previous.lastRun?.status) && isTerminalStatus(next.lastRun?.status);
}

/** 本周期的这次运行刚结束：lastRun 已是终态且与上一次不是同一次（id 或结束时间变了）。
 *  `active` 是租户范围的，别的周期同步结束时本周期的旧 lastRun 不能再报一遍。 */
export function runJustFinished(
  previous: PeriodSyncStateLike | undefined,
  next: PeriodSyncStateLike | undefined,
): boolean {
  if (!previous || !next || !justFinished(previous, next)) return false;
  const run = next.lastRun;
  if (!run || !isTerminalStatus(run.status)) return false;
  const before = previous.lastRun;
  return run.runId !== before?.runId || run.finishedAtUtc !== before?.finishedAtUtc;
}
