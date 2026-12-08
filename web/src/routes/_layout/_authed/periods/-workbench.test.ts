import { describe, expect, it } from "vitest";
import { IMPORT_KIND } from "@/routes/_layout/_authed/imports/-imports";
import {
  affectingSetupIssues,
  coverageState,
  shouldKeepPolling,
  visibleCoverageRows,
  workbenchActions,
  type WorkbenchPermissions,
} from "./-workbench";

const all: WorkbenchPermissions = {
  summarize: true,
  close: true,
  reopen: true,
  recalculate: true,
  import: true,
};

describe("workbenchActions", () => {
  it("open or reopened: summarize, recalculate and import, close only once ended; closed: only reopen", () => {
    expect(workbenchActions(0, true, all)).toEqual(["summarize", "close", "recalculate", "import"]);
    expect(workbenchActions(0, false, all)).toEqual(["summarize", "recalculate", "import"]);
    expect(workbenchActions(2, true, all)).toEqual(["summarize", "close", "recalculate", "import"]);
    expect(workbenchActions(1, true, all)).toEqual(["reopen"]);
  });

  it("drops each action whose permission is missing", () => {
    expect(workbenchActions(0, true, { ...all, close: false, import: false })).toEqual(["summarize", "recalculate"]);
    expect(workbenchActions(0, true, { ...all, summarize: false, recalculate: false })).toEqual(["close", "import"]);
    expect(workbenchActions(1, true, { ...all, reopen: false })).toEqual([]);
  });
});

describe("visibleCoverageRows", () => {
  it("keeps active upload kinds and hidden kinds this period imported, drops unused hidden kinds", () => {
    const imported = { kind: IMPORT_KIND.Roster, lastBatchId: "b1" };
    expect(
      visibleCoverageRows([{ kind: IMPORT_KIND.HrRoster }, imported, { kind: IMPORT_KIND.Termination }]),
    ).toEqual([{ kind: IMPORT_KIND.HrRoster }, imported]);
  });
});

describe("shouldKeepPolling", () => {
  it("keeps polling while queued, running or not yet loaded, stops on every terminal status", () => {
    expect([undefined, 0, 1].map(shouldKeepPolling)).toEqual([true, true, true]);
    expect([2, 3, 4].map(shouldKeepPolling)).toEqual([false, false, false]);
  });
});

describe("coverageState", () => {
  const batch = { lastBatchId: "b1" };
  it.each([
    ["no batch", { kind: IMPORT_KIND.Punch }, "missing"],
    ["snapshot kind has no range", { kind: IMPORT_KIND.Roster, ...batch }, "synced"],
    ["batch without a reported range", { kind: IMPORT_KIND.Punch, ...batch }, "imported"],
    [
      "range spans the period",
      { kind: IMPORT_KIND.Punch, ...batch, coveredFrom: "2026-10-01", coveredThrough: "2026-10-31" },
      "complete",
    ],
    [
      "range starts late",
      { kind: IMPORT_KIND.Schedule, ...batch, coveredFrom: "2026-10-17", coveredThrough: "2026-10-31" },
      "gap",
    ],
    [
      "range ends early",
      { kind: IMPORT_KIND.Punch, ...batch, coveredFrom: "2026-10-01", coveredThrough: "2026-10-20" },
      "gap",
    ],
    [
      "HR roster is in-place but judged by its range",
      { kind: IMPORT_KIND.HrRoster, ...batch, coveredFrom: "2026-10-01", coveredThrough: "2026-10-31" },
      "complete",
    ],
  ])("%s", (_name, item, expected) => {
    expect(coverageState(item, "2026-10-01", "2026-10-31")).toBe(expected);
  });
});

describe("affectingSetupIssues", () => {
  it("leaves out notice-only kinds, counts unknown kinds, largest first", () => {
    expect(
      affectingSetupIssues({
        ScheduleBlocked: 1,
        UnboundAccountSkipped: 5,
        SomethingNew: 2,
        NoSchedule: 0,
        RuleConflict: undefined,
        AssignmentRuleMismatch: 11,
        ContactNotOnRoster: 13,
        IgnoredRuleName: 2,
      }),
    ).toEqual({
      total: 8,
      types: [
        { type: "UnboundAccountSkipped", count: 5 },
        { type: "SomethingNew", count: 2 },
        { type: "ScheduleBlocked", count: 1 },
      ],
    });
  });
});
