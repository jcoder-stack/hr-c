import { describe, expect, it } from "vitest";
import { AbpApiError } from "@/api/mutator";
import {
  BULK_STATUS,
  bulkMutationErrorAction,
  createFailureMark,
  createSerialQueue,
  defaultBulkMonth,
  discardedShowsExecution,
  existingTaskId,
  fileToggle,
  itemCountsShown,
  MAX_BULK_IMPORT_BYTES,
  MAX_BULK_IMPORT_FILES,
  MAX_IMPORT_FILE_BYTES,
  monthMismatch,
  needsRecalculation,
  periodChoices,
  periodPendingKey,
  prefilterFiles,
  previewRows,
  replaceMonthPeriod,
  shouldPollTask,
  stepProgress,
  stepStates,
  uploadProblemKey,
} from "./-bulk-imports";
import type { BulkPeriod } from "./-bulk-imports";

function file(name: string, size = 10): File {
  const f = new File(["x"], name);
  Object.defineProperty(f, "size", { value: size });
  return f;
}

describe("prefilterFiles accepts xls", () => {
  it("lets legacy .xls through and still rejects .csv", () => {
    const r = prefilterFiles([file("a.xls"), file("b.csv")]);
    expect(r.accepted.map((f) => f.name)).toEqual(["a.xls"]);
    expect(r.rejected.map((x) => x.file.name)).toEqual(["b.csv"]);
  });
});

describe("needsRecalculation", () => {
  it.each([
    [[{ kind: 12 }], false],
    [[{ kind: 11 }], false],
    [[{ kind: 12 }, { kind: 0 }], true],
    [[{ kind: 0, excluded: true }, { kind: 12 }], false],
    [[], false],
  ])("%j -> %s", (items, expected) => {
    expect(needsRecalculation(items)).toBe(expected);
  });
});

describe("prefilterFiles", () => {
  it("drops lock files, rejects bad files without rejecting the rest, and flags the limits", () => {
    const lock = prefilterFiles([file("请假.xlsx"), file("~$请假.xlsx")]);
    expect(lock.accepted.map((f) => f.name)).toEqual(["请假.xlsx"]);
    expect(lock.ignoredLockFiles).toBe(1);

    const r = prefilterFiles([file("a.csv"), file("b.xlsx", MAX_IMPORT_FILE_BYTES + 1), file("c.xlsx")]);
    expect(r.rejected.map((x) => [x.file.name, x.reason])).toEqual([["a.csv", "notXlsx"], ["b.xlsx", "tooLarge"]]);
    expect(r.accepted.map((f) => f.name)).toEqual(["c.xlsx"]);

    const big = Array.from({ length: 4 }, (_, i) => file(`${i}.xlsx`, MAX_BULK_IMPORT_BYTES / 3));
    expect(prefilterFiles(big).totalTooLarge).toBe(true);
    const many = Array.from({ length: MAX_BULK_IMPORT_FILES + 1 }, (_, i) => file(`${i}.xlsx`));
    expect(prefilterFiles(many).tooMany).toBe(true);
  });
});

describe("uploadProblemKey", () => {
  it("asks for files, asks to remove the red ones, or has no problem", () => {
    const many = Array.from({ length: MAX_BULK_IMPORT_FILES + 1 }, (_, i) => file(`${i}.xlsx`));
    const cases: [File[], string | null][] = [
      [[], "App::BulkImport:NoFiles"],
      [[file("a.csv")], "App::BulkImport:NoFiles"],
      [[file("a.xlsx"), file("b.csv")], "App::BulkImport:RemoveRejectedFiles"],
      [many, "App::BulkImport:RemoveRejectedFiles"],
      [[file("a.xlsx"), file("~$a.xlsx")], null],
    ];
    for (const [files, key] of cases) expect(uploadProblemKey(prefilterFiles(files))).toBe(key);
  });
});

describe("defaultBulkMonth", () => {
  it("is the tenant's previous calendar month", () => {
    expect(defaultBulkMonth("2026-10-01")).toBe("2026-09-01");
    expect(defaultBulkMonth("2026-01-15")).toBe("2025-12-01");
  });
});

const roster = { id: "i1", kind: 9, executionOrder: 1, excluded: false, outcome: 0, dominantMonth: null };
const leave = { id: "i2", kind: 1, executionOrder: 3, excluded: false, outcome: 0, dominantMonth: null };
const outing = { id: "i3", kind: 2, executionOrder: 4, excluded: false, outcome: 0, dominantMonth: null };
const punch = { id: "i4", kind: 0, executionOrder: 2, excluded: false, outcome: 0, dominantMonth: "2026-08-01" };

function task(overrides: Record<string, unknown> = {}) {
  return {
    id: "t",
    status: BULK_STATUS.AwaitingConfirmation,
    month: "2026-09-01",
    files: [
      { id: "f1", uploadIndex: 0, fileName: "假勤.xlsx", recognition: 2, items: [{ ...leave }, { ...outing }] },
      { id: "f2", uploadIndex: 1, fileName: "统计.xlsx", recognition: 5, items: [] },
      { id: "f3", uploadIndex: 2, fileName: "花名册.xlsx", recognition: 2, items: [{ ...roster }] },
      { id: "f4", uploadIndex: 3, fileName: "打卡.xlsx", recognition: 2, items: [{ ...punch }] },
    ],
    periods: [],
    blockers: [],
    ...overrides,
  } as never;
}

type Items = { files: { items: { outcome?: number; excluded: boolean }[] }[] };

describe("previewRows", () => {
  it("orders by execution, keeps a file's items together and puts files without items last", () => {
    expect(previewRows(task()).map((r) => [r.file.fileName, r.item?.id ?? null])).toEqual([
      ["花名册.xlsx", "i1"],
      ["打卡.xlsx", "i4"],
      ["假勤.xlsx", "i2"],
      ["假勤.xlsx", "i3"],
      ["统计.xlsx", null],
    ]);
  });
});

describe("monthMismatch", () => {
  it("reports the punch month when it differs from the chosen month, ignoring excluded items", () => {
    expect(monthMismatch(task())).toBe("2026-08");
    expect(monthMismatch(task({ month: "2026-08-01" }))).toBeNull();
    const t = task();
    (t as Items).files[3].items[0].excluded = true;
    expect(monthMismatch(t)).toBeNull();
  });
});

describe("stepProgress", () => {
  it("counts finished included items and settled runs; a missing outcome is unfinished", () => {
    const t = task({
      status: BULK_STATUS.Recalculating,
      periods: [{ runId: "r1", runStatus: 2 }, { runId: "r2", runStatus: 1 }, { skip: 1 }],
    });
    (t as Items).files[2].items[0].outcome = 1;
    (t as Items).files[0].items[0].outcome = undefined;
    (t as Items).files[0].items[1].excluded = true;
    expect(stepProgress(t)).toEqual({ imported: 1, items: 3, runsSettled: 1, runs: 2 });
  });
});

describe("fileToggle", () => {
  it("has no action for a single-item file, excludes the included ones, restores once all are excluded", () => {
    expect(fileToggle({ items: [{ id: "a", excluded: false }] } as never)).toBeNull();
    expect(fileToggle({ items: [{ id: "a", excluded: false }, { id: "b", excluded: true }] } as never)).toEqual({
      excluded: true,
      itemIds: ["a"],
    });
    expect(fileToggle({ items: [{ id: "a", excluded: true }, { id: "b", excluded: true }] } as never)).toEqual({
      excluded: false,
      itemIds: ["a", "b"],
    });
  });
});

describe("itemCountsShown", () => {
  it("hides counts for excluded items, items stopped before running, and items without a batch", () => {
    expect(itemCountsShown({ excluded: true, outcome: 1, batch: { id: "b" } } as never)).toBe(false);
    expect(itemCountsShown({ outcome: 3, batch: { id: "b" } } as never)).toBe(false);
    expect(itemCountsShown({ outcome: 2 } as never)).toBe(false);
    expect(itemCountsShown({ outcome: 1, batch: { id: "b" } } as never)).toBe(true);
  });
});

describe("shouldPollTask", () => {
  it("polls while unfinished, and a completed task until its runs are done", () => {
    expect(shouldPollTask(undefined)).toBe(true);
    expect(shouldPollTask(task({ status: BULK_STATUS.Importing }))).toBe(true);
    expect(shouldPollTask(task({ status: BULK_STATUS.AwaitingConfirmation }))).toBe(false);
    expect(shouldPollTask(task({ status: BULK_STATUS.Completed, periods: [{ runId: "r", runStatus: 1 }] }))).toBe(true);
    expect(shouldPollTask(task({ status: BULK_STATUS.Completed, periods: [{ runId: "r", runStatus: 2 }] }))).toBe(false);
  });
});

describe("discardedShowsExecution", () => {
  it("is true only once an included item was processed", () => {
    expect(discardedShowsExecution(task({ status: BULK_STATUS.Discarded }))).toBe(false);

    const ran = task({ status: BULK_STATUS.Discarded });
    (ran as Items).files[2].items[0].outcome = 1;
    expect(discardedShowsExecution(ran)).toBe(true);

    const excluded = task({ status: BULK_STATUS.Discarded });
    const item = (excluded as Items).files[2].items[0];
    item.excluded = true;
    item.outcome = 4;
    expect(discardedShowsExecution(excluded)).toBe(false);
  });
});

describe("periodPendingKey", () => {
  it("is empty with a run or skip, waiting while working, not started once given up, empty when finished", () => {
    const cases: [number, object, string | null][] = [
      [BULK_STATUS.Recalculating, { runId: "r" }, null],
      [BULK_STATUS.Discarded, { skip: 1 }, null],
      [BULK_STATUS.WaitingForJobs, {}, "App::BulkImport:PeriodWaiting"],
      [BULK_STATUS.Recalculating, {}, "App::BulkImport:PeriodWaiting"],
      [BULK_STATUS.Discarded, {}, "App::BulkImport:PeriodNotStartedDiscarded"],
      [BULK_STATUS.Completed, {}, null],
    ];
    for (const [status, period, key] of cases) expect(periodPendingKey({ status } as never, period)).toBe(key);
  });
});

describe("stepStates", () => {
  it("derives import / wait / recalculate states from task status and its periods", () => {
    const C = BULK_STATUS.Completed;
    const D = BULK_STATUS.Discarded;
    const cases: [Record<string, unknown>, string[]][] = [
      [{ status: BULK_STATUS.Importing }, ["current", "upcoming", "upcoming"]],
      [{ status: BULK_STATUS.WaitingForJobs }, ["done", "current", "upcoming"]],
      [{ status: BULK_STATUS.Recalculating }, ["done", "done", "current"]],
      [{ status: BULK_STATUS.Stopped }, ["failed", "skipped", "skipped"]],
      // 没有可发起的周期（skip 1）不算失败
      [{ status: C, periods: [{ runId: "a", runStatus: 2 }, { skip: 1 }] }, ["done", "done", "done"]],
      [{ status: C, periods: [{ runId: "r", runStatus: 1 }] }, ["done", "done", "current"]],
      [{ status: C, stopReason: "x", periods: [{ skip: 3 }] }, ["done", "skipped", "skipped"]],
      [{ status: C, periods: [{ skip: 5 }, { runId: "r", runStatus: 2 }] }, ["done", "done", "failed"]],
      [{ status: D, periods: [{ skip: 5 }] }, ["done", "done", "failed"]],
      [{ status: C, periods: [{ skip: 5 }, { runId: "r", runStatus: 1 }] }, ["done", "done", "current"]],
      [{ status: D, periods: [{}] }, ["done", "skipped", "skipped"]],
      [{ status: D, periods: [{ runId: "r", runStatus: 1 }] }, ["done", "done", "current"]],
    ];
    for (const [overrides, expected] of cases) {
      const s = stepStates(task(overrides));
      expect([s.import, s.wait, s.recalculate], JSON.stringify(overrides)).toEqual(expected);
    }
  });
});

function apiError(status: number, error?: { code?: string; data?: Record<string, unknown> }) {
  return new AbpApiError(status, error ? { error } : undefined, "POST", "/api/attendance/bulk-imports");
}

describe("bulkMutationErrorAction", () => {
  it("opens the active task, refreshes a stale view, toasts everything else", () => {
    expect(bulkMutationErrorAction(apiError(403, { code: "Attendance:010413" }))).toBe("openExisting");
    expect(bulkMutationErrorAction(apiError(403, { code: "Attendance:010414" }))).toBe("refresh");
    expect(bulkMutationErrorAction(apiError(409))).toBe("refresh");
    expect(bulkMutationErrorAction(apiError(403, { code: "Attendance:010415" }))).toBe("toast");
    expect(bulkMutationErrorAction(apiError(500))).toBe("toast");
    expect(bulkMutationErrorAction(new TypeError("Failed to fetch"))).toBe("toast");
  });
});

describe("existingTaskId", () => {
  it("reads a string id the backend attaches, otherwise null", () => {
    expect(existingTaskId(apiError(403, { code: "Attendance:010413", data: { Id: "abc" } }))).toBe("abc");
    expect(existingTaskId(apiError(403, { code: "Attendance:010413", data: { id: "def" } }))).toBe("def");
    expect(existingTaskId(apiError(403, { code: "Attendance:010413" }))).toBeNull();
    expect(existingTaskId(apiError(403, { code: "Attendance:010413", data: { Id: 7 } }))).toBeNull();
    expect(existingTaskId(new Error("x"))).toBeNull();
  });
});

describe("replaceMonthPeriod", () => {
  it("swaps the old month's period for the new one only when it was selected", () => {
    const cases: [string[], string | null, string[]][] = [
      [["2026-07", "2026-09"], "2026-08-01", ["2026-07", "2026-08"]],
      [["2026-07"], "2026-08-01", ["2026-07"]],
      [["2026-07", "2026-09"], "2026-09-15", ["2026-07", "2026-09"]],
      [["2026-09"], null, []],
      [["2026-08", "2026-09"], "2026-08-01", ["2026-08"]],
    ];
    for (const [selected, next, expected] of cases) {
      expect(replaceMonthPeriod(selected, "2026-09-01", next)).toEqual(expected);
    }
  });
});

describe("periodChoices", () => {
  it("splits the estimate into selectable, closed and not started", () => {
    const choices = periodChoices([
      { periodCode: "2026-06", skip: 1 },
      { periodCode: "2026-08" },
      { periodCode: "2026-09", skip: null } as unknown as BulkPeriod,
      { periodCode: "2026-11", skip: 2 },
      { periodCode: "2026-12", skip: 2 },
    ]);
    expect(choices.selectable.map((p) => p.periodCode)).toEqual(["2026-08", "2026-09"]);
    expect(choices.closed).toEqual(["2026-06"]);
    expect(choices.notStarted).toEqual(["2026-11", "2026-12"]);
  });
});

describe("createSerialQueue", () => {
  const deferred = () => {
    let resolve!: () => void;
    let reject!: (e: Error) => void;
    const promise = new Promise<void>((res, rej) => {
      resolve = res;
      reject = rej;
    });
    return { promise, resolve, reject };
  };

  const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

  it("starts the next job only after the previous one finished, and it reads the newest state", async () => {
    const queue = createSerialQueue();
    const gate = deferred();
    let selection = ["a"];
    const events: string[] = [];
    const first = queue.enqueue(async () => {
      events.push("first:start");
      await gate.promise;
      events.push("first:end");
    });
    const second = queue.enqueue(async () => {
      events.push(`second:start:${selection.join(",")}`);
    });
    await settle();
    expect(events).toEqual(["first:start"]);
    expect(queue.isIdle()).toBe(false);

    selection = ["a", "b"];
    gate.resolve();
    await Promise.all([first, second]);

    expect(events).toEqual(["first:start", "first:end", "second:start:a,b"]);
    expect(queue.isIdle()).toBe(true);
  });

  it("holds the next job until the failed one rejected, then still runs it", async () => {
    const queue = createSerialQueue();
    const gate = deferred();
    const events: string[] = [];
    const failing = queue.enqueue(async () => {
      events.push("first:start");
      await gate.promise;
    });
    const failure = failing.then(
      () => "resolved",
      (e: Error) => `rejected:${e.message}`,
    );
    const next = queue.enqueue(async () => {
      events.push("second:start");
    });
    await settle();
    expect(events).toEqual(["first:start"]);

    gate.reject(new Error("boom"));
    await next;

    expect(await failure).toBe("rejected:boom");
    expect(events).toEqual(["first:start", "second:start"]);
    expect(queue.isIdle()).toBe(true);
  });
});

describe("createFailureMark", () => {
  it("lets a job queued behind a failed one see the failure and skip", async () => {
    const queue = createSerialQueue();
    const mark = createFailureMark();
    const sent: string[] = [];
    const failing = queue
      .enqueue(mark.track(() => Promise.reject(new Error("boom"))))
      .catch(() => "rejected");
    const start = queue.enqueue(async () => {
      if (mark.hasFailed()) return;
      sent.push("start");
    });

    await Promise.all([failing, start]);

    expect(await failing).toBe("rejected");
    expect(sent).toEqual([]);
  });

  it("runs the job when nothing failed, and forgets a failure after reset", async () => {
    const queue = createSerialQueue();
    const mark = createFailureMark();
    const sent: string[] = [];
    await queue.enqueue(mark.track(async () => "saved"));
    await queue.enqueue(async () => {
      if (!mark.hasFailed()) sent.push("first");
    });

    await queue.enqueue(mark.track(() => Promise.reject(new Error("boom")))).catch(() => {});
    mark.reset();
    await queue.enqueue(async () => {
      if (!mark.hasFailed()) sent.push("second");
    });

    expect(sent).toEqual(["first", "second"]);
  });
});
