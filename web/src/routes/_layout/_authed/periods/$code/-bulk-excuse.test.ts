import { describe, expect, it } from "vitest";
import type { JcStackAttendanceCorrectionBulkExcusePreviewDto as PreviewDto } from "@/api/models";
import { exportUpstreamPath, parseExportSearch } from "@/components/attendance/export-query";
import { bulkExcuseExportUrl, canImport, groupSkips } from "@/routes/_layout/_authed/periods/$code/-bulk-excuse";

const GROUP = "3a2383b6-d0f0-757e-638b-a89c8ec07b20";

describe("批量豁免旷工导出", () => {
  it("考勤组以重复键带到上游的豁免表导出", () => {
    const parsed = parseExportSearch(new URL(bulkExcuseExportUrl("2026-11", [GROUP]), "https://app.local"));
    if (!parsed.success) throw new Error("export link rejected");
    const [path, query] = exportUpstreamPath(parsed.data).split("?");
    expect(path).toBe("/api/attendance/periods/2026-11/bulk-excuse/export");
    expect(new URLSearchParams(query ?? "").getAll("AttendanceGroupIds")).toEqual([GROUP]);
  });
});

describe("groupSkips", () => {
  it("按原因分组计数，按原因顺序，没有的原因不列", () => {
    const groups = groupSkips([
      { row: 3, reason: 1 },
      { row: 5, reason: 1 },
    ]);
    expect(groups.map((group) => [group.reason, group.items.map((item) => item.row)])).toEqual([[1, [3, 5]]]);
  });
});

describe("canImport", () => {
  const file = new File(["a"], "a.xlsx");
  const other = new File(["b"], "b.xlsx");
  const ok: PreviewDto = { days: 2, people: 1, skipped: [], errors: [] };
  it.each<[string, PreviewDto | null, File | null, File | null, boolean]>([
    ["预览通过", ok, file, file, true],
    ["还没预览", null, null, file, false],
    ["有错误整份不导", { ...ok, errors: [{ row: 2, message: "x" }] }, file, file, false],
    ["没有要豁免的天", { ...ok, days: 0 }, file, file, false],
    ["换了文件要重新预览", ok, file, other, false],
  ])("%s", (_, preview, previewedFile, current, expected) => {
    expect(canImport(preview, previewedFile, current)).toBe(expected);
  });
});
