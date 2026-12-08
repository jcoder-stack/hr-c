import { describe, expect, it } from "vitest";
import {
  canRollback,
  IMPORT_BATCH_STATUS,
  IMPORT_KIND,
  IMPORT_ORIGIN,
  isInPlaceUpdate,
  notBoundSkipCount,
  showNotBoundHint,
  validateImportMonth,
} from "./-imports";

describe("notBoundSkipCount", () => {
  it("sums the count for the account-not-bound reason, 0 when none or no skips", () => {
    expect(
      notBoundSkipCount([
        { reason: 12, count: 3 },
        { reason: 2, count: 1 },
      ]),
    ).toBe(3);
    expect(notBoundSkipCount([{ reason: 2, count: 1 }])).toBe(0);
    expect(notBoundSkipCount(null)).toBe(0);
  });
});

describe("showNotBoundHint", () => {
  it("shows only for a really imported batch with not-bound skips", () => {
    const notBound = [{ reason: 12, count: 3 }];
    const cases: [number, boolean, { reason: number; count: number }[], boolean][] = [
      [IMPORT_BATCH_STATUS.Imported, false, notBound, true],
      [IMPORT_BATCH_STATUS.Imported, true, notBound, false],
      [IMPORT_BATCH_STATUS.RolledBack, false, notBound, false],
      [IMPORT_BATCH_STATUS.Imported, false, [{ reason: 2, count: 1 }], false],
    ];
    for (const [status, dryRun, skips, expected] of cases) {
      expect(showNotBoundHint({ status, dryRun, skips } as never), JSON.stringify({ status, dryRun, skips })).toBe(expected);
    }
  });
});

describe("canRollback", () => {
  it("allows only really imported non-directory batches; directory batches updated employees in place", () => {
    const cases: [number, boolean, number, boolean][] = [
      [IMPORT_BATCH_STATUS.Imported, false, IMPORT_KIND.Punch, true],
      [IMPORT_BATCH_STATUS.Imported, false, IMPORT_KIND.Schedule, true],
      [IMPORT_BATCH_STATUS.Imported, true, IMPORT_KIND.Punch, false],
      [IMPORT_BATCH_STATUS.Failed, false, IMPORT_KIND.Punch, false],
      [IMPORT_BATCH_STATUS.RolledBack, false, IMPORT_KIND.Punch, false],
    ];
    for (const [status, dryRun, kind, expected] of cases) {
      expect(canRollback({ status, dryRun, kind } as never), JSON.stringify({ status, dryRun, kind })).toBe(expected);
    }
    for (const kind of [IMPORT_KIND.Roster, IMPORT_KIND.HrRoster, IMPORT_KIND.Termination, IMPORT_KIND.Tag]) {
      expect(isInPlaceUpdate(kind)).toBe(true);
      expect(canRollback({ status: IMPORT_BATCH_STATUS.Imported, dryRun: false, kind })).toBe(false);
    }
  });

  it("refuses batches created by the WeCom sync", () => {
    const batch = { status: IMPORT_BATCH_STATUS.Imported, dryRun: false, kind: IMPORT_KIND.Punch };
    expect(canRollback({ ...batch, origin: IMPORT_ORIGIN.Upload })).toBe(true);
    expect(canRollback({ ...batch, origin: IMPORT_ORIGIN.Sync })).toBe(false);
  });
});

describe("validateImportMonth", () => {
  it("requires a month for the HR roster and the clerk sheets and ignores it for other kinds", () => {
    expect(validateImportMonth(String(IMPORT_KIND.HrRoster), "")).toBe(false);
    expect(validateImportMonth(String(IMPORT_KIND.FrontlineSheet), "")).toBe(false);
    expect(validateImportMonth(String(IMPORT_KIND.HrRoster), "2026-08-01")).toBe(true);
    expect(validateImportMonth(String(IMPORT_KIND.Punch), "")).toBe(true);
  });
});
