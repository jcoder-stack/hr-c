import { describe, expect, it } from "vitest";
import { parseExportSearch } from "@/components/attendance/export-query";
import { dataExportRows, issueExportTargets } from "@/routes/_layout/_authed/periods/$code/-data-export";

const PERIOD = { code: "2026-11", dateFrom: "2026-10-26", dateTo: "2026-11-25" };
const PERMISSIONS = [
  "Attendance.Periods.Export",
  "Attendance.Punches",
  "Attendance.Periods",
  "Attendance.Corrections",
  "Attendance.FlexibleHours.Export",
  "Attendance.Calculation",
];
const canWith = (granted: readonly string[]) => (policy: string) => granted.includes(policy);
const keys = (granted: readonly string[]) => dataExportRows(canWith(granted), PERIOD).map((row) => row.key);

describe("dataExportRows", () => {
  it("lists all rows in group order when everything is granted", () => {
    const rows = dataExportRows(canWith(PERMISSIONS), PERIOD);
    expect(rows.map((row) => `${row.group}:${row.key}`)).toEqual([
      "report:period",
      "report:issues",
      "report:setup-issues",
      "report:schedule-anomalies",
      "report:overtime-reviews",
      "report:corrections",
      "frontline:frontline-workbench",
      "frontline:leave-chase",
      "frontline:department-sheets",
      "makeup:bulk-makeup",
      "makeup:overtime-machine",
    ]);
  });

  it.each([
    ["Attendance.FlexibleHours.Export", ["overtime-machine"]],
    ["Attendance.Calculation", ["bulk-makeup"]],
    ["Attendance.Periods.Export", ["period", "issues", "setup-issues", "department-sheets"]],
    ["Attendance.Punches", ["schedule-anomalies"]],
    ["Attendance.Corrections", ["corrections"]],
    ["Attendance.Periods", ["overtime-reviews", "frontline-workbench", "leave-chase"]],
  ])("hides the rows that need %s when it is missing", (missing, hidden) => {
    const shown = keys(PERMISSIONS.filter((policy) => policy !== missing));
    for (const key of hidden) expect(shown).not.toContain(key);
    expect(shown).toHaveLength(11 - hidden.length);
  });

  it("returns nothing without any permission", () => {
    expect(keys([])).toEqual([]);
  });

  it("the monthly summary and calculation issues rows open their own options", () => {
    const rows = dataExportRows(canWith(PERMISSIONS), PERIOD);
    expect(rows.filter((row) => row.options).map((row) => `${row.key}:${row.options}`)).toEqual([
      "period:period",
      "issues:issues",
    ]);
  });

  it("carries the period range on the flexible-hours link and all four categories on the makeup link", () => {
    const rows = dataExportRows(canWith(PERMISSIONS), PERIOD);
    const machine = new URL(rows.find((row) => row.key === "overtime-machine")!.href, "http://x");
    expect(machine.searchParams.get("from")).toBe("2026-10-26");
    expect(machine.searchParams.get("to")).toBe("2026-11-25");
    const makeup = new URL(rows.find((row) => row.key === "bulk-makeup")!.href, "http://x");
    expect(makeup.searchParams.getAll("categories")).toEqual(["0", "1", "2", "3"]);
  });

  it("every link passes the export route's validation", () => {
    for (const row of dataExportRows(canWith(PERMISSIONS), PERIOD)) {
      const parsed = parseExportSearch(new URL(row.href, "http://x"));
      expect(parsed.success, row.key).toBe(true);
    }
  });
});

describe("issueExportTargets", () => {
  const GROUP = "3a1f0000-0000-0000-0000-000000000001";
  const targets = (granted: readonly string[]) => issueExportTargets(canWith(granted), PERIOD.code, [GROUP]);

  it.each([
    ["all", "issues", undefined, []],
    ["absent", "bulk-excuse", "bulk-excuse", []],
    ["missing", "bulk-makeup", "bulk-makeup", []],
    ["late", "issues", undefined, ["1"]],
    ["early-leave", "issues", undefined, ["2"]],
    ["shift-mismatch", "issues", undefined, ["32"]],
  ] as const)("%s downloads the %s file and imports via %s", (type, kind, imports, issueTypes) => {
    const target = targets(PERMISSIONS).find((item) => item.type === type)!;
    expect(target.imports).toBe(imports);
    const url = new URL(target.href, "http://x");
    expect(url.searchParams.get("kind")).toBe(kind);
    expect(url.searchParams.getAll("attendanceGroupIds")).toEqual([GROUP]);
    expect(url.searchParams.getAll("issueTypes")).toEqual(issueTypes);
    expect(parseExportSearch(url).success, type).toBe(true);
  });

  it("missing punches export all four make-up categories", () => {
    const missing = targets(PERMISSIONS).find((item) => item.type === "missing")!;
    expect(new URL(missing.href, "http://x").searchParams.getAll("categories")).toEqual(["0", "1", "2", "3"]);
  });

  it.each([
    ["Attendance.Periods.Export", ["absent", "missing"]],
    ["Attendance.Calculation", ["all", "late", "early-leave", "shift-mismatch"]],
  ])("without %s only %j remain", (missing, remaining) => {
    expect(targets(PERMISSIONS.filter((policy) => policy !== missing)).map((item) => item.type)).toEqual(remaining);
  });
});
