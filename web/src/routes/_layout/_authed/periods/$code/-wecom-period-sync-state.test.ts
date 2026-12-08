import { describe, expect, it } from "vitest";
import {
  justFinished,
  PERIOD_SYNC_BLOCK,
  periodSyncView,
  RUN_STATUS,
  runJustFinished,
} from "@/routes/_layout/_authed/periods/$code/-wecom-period-sync-state";

describe("periodSyncView", () => {
  it("没有被挡也没有进行中的同步时按钮可用", () => {
    const view = periodSyncView({
      block: PERIOD_SYNC_BLOCK.None,
      active: false,
    });
    expect(view.buttonDisabled).toBe(false);
    expect(view.reasonKey).toBeUndefined();
    expect(view.polling).toBe(false);
  });

  it.each([
    PERIOD_SYNC_BLOCK.NotConfigured,
    PERIOD_SYNC_BLOCK.PeriodClosed,
    PERIOD_SYNC_BLOCK.BeforeSyncFrom,
    PERIOD_SYNC_BLOCK.PeriodNotStarted,
  ])("block=%s 时按钮不可用并给出自己的原因", (block) => {
    const view = periodSyncView({ block, active: false });
    expect(view.buttonDisabled).toBe(true);
    expect(view.reasonKey).toBeTruthy();
  });

  it("每种被挡的情形原因词条互不相同", () => {
    const keys = [1, 2, 3, 4, 5].map((block) => periodSyncView({ block, active: false }).reasonKey);
    expect(new Set(keys).size).toBe(5);
  });

  it("同步进行中按钮不可用并轮询", () => {
    const view = periodSyncView({
      block: PERIOD_SYNC_BLOCK.None,
      active: true,
    });
    expect(view.buttonDisabled).toBe(true);
    expect(view.polling).toBe(true);
  });

  it("别处的同步占着队列时按钮不可用并给出等待原因", () => {
    const idle = { status: RUN_STATUS.Succeeded };
    const view = periodSyncView({ block: PERIOD_SYNC_BLOCK.None, active: true, lastRun: idle });
    expect(view.buttonDisabled).toBe(true);
    expect(view.reasonKey).toBeTruthy();
    const own = periodSyncView({ block: PERIOD_SYNC_BLOCK.None, active: true, lastRun: { status: RUN_STATUS.Running } });
    expect(own.reasonKey).toBeUndefined();
  });

  it("还没取到状态时按钮不可用、不轮询", () => {
    const view = periodSyncView(undefined);
    expect(view.buttonDisabled).toBe(true);
    expect(view.polling).toBe(false);
  });
});

describe("justFinished", () => {
  const run = (status: number) => ({ status });

  it.each([
    [RUN_STATUS.Queued, RUN_STATUS.Succeeded],
    [RUN_STATUS.Queued, RUN_STATUS.PartiallySucceeded],
    [RUN_STATUS.Queued, RUN_STATUS.Failed],
    [RUN_STATUS.Running, RUN_STATUS.Succeeded],
    [RUN_STATUS.Running, RUN_STATUS.PartiallySucceeded],
    [RUN_STATUS.Running, RUN_STATUS.Failed],
  ])("进行中 %s 变成终态 %s 算刚结束", (from, to) => {
    expect(justFinished({ active: true, lastRun: run(from) }, { active: false, lastRun: run(to) })).toBe(
      true,
    );
  });

  it.each([
    [RUN_STATUS.Queued, RUN_STATUS.Running],
    [RUN_STATUS.Running, RUN_STATUS.Running],
    [RUN_STATUS.Succeeded, RUN_STATUS.Succeeded],
    [RUN_STATUS.Failed, RUN_STATUS.Succeeded],
  ])("%s 到 %s 不算刚结束", (from, to) => {
    expect(justFinished({ active: false, lastRun: run(from) }, { active: false, lastRun: run(to) })).toBe(
      false,
    );
  });

  it("active 从真变假算刚结束，即使上一次运行记录读不出", () => {
    expect(justFinished({ active: true }, { active: false })).toBe(true);
  });

  it("没有上一次状态（首次加载）不算刚结束", () => {
    expect(
      justFinished(undefined, {
        active: false,
        lastRun: run(RUN_STATUS.Succeeded),
      }),
    ).toBe(false);
  });
});

describe("runJustFinished", () => {
  const old = { runId: "a", status: RUN_STATUS.Failed, finishedAtUtc: "2026-11-01T00:00:00Z" };

  it("别的周期的同步结束时，本周期没变的旧运行不提示", () => {
    expect(runJustFinished({ active: true, lastRun: old }, { active: false, lastRun: old })).toBe(false);
  });

  it("本周期的运行结束时提示", () => {
    const running = { runId: "b", status: RUN_STATUS.Running };
    const done = { runId: "b", status: RUN_STATUS.Succeeded, finishedAtUtc: "2026-11-06T00:00:00Z" };
    expect(runJustFinished({ active: true, lastRun: running }, { active: false, lastRun: done })).toBe(true);
  });
});
