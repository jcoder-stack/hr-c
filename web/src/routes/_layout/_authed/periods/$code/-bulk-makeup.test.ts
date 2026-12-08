import { describe, expect, it } from "vitest";
import type { JcStackAttendanceCorrectionBulkMakeupPreviewDto as PreviewDto } from "@/api/models";
import { exportUpstreamPath, parseExportSearch } from "@/components/attendance/export-query";
import {
  BULK_MAKEUP_CATEGORIES,
  BULK_MAKEUP_CATEGORY,
  bulkMakeupExportUrl,
  canImport,
  exportCategories,
  groupSkips,
} from "@/routes/_layout/_authed/periods/$code/-bulk-makeup";

const GROUP = "3a2383b6-d0f0-757e-638b-a89c8ec07b20";

/** 从页面链接经 BFF 解析到上游地址，取上游收到的查询参数。 */
function upstream(href: string): URLSearchParams {
  const parsed = parseExportSearch(new URL(href, "https://app.local"));
  if (!parsed.success) throw new Error("export link rejected");
  return new URLSearchParams(exportUpstreamPath(parsed.data).split("?")[1] ?? "");
}

describe("批量补卡导出的分类", () => {
  it("从企微无打卡记录页打开时只导出那一类，不管勾选了什么", () => {
    const href = bulkMakeupExportUrl("2026-11", exportCategories(true, [...BULK_MAKEUP_CATEGORIES]), []);
    expect(upstream(href!).getAll("Categories")).toEqual([String(BULK_MAKEUP_CATEGORY.WeComNoRecord)]);
  });

  it("工作台打开时按勾选导出，分类与考勤组都以重复键带到上游", () => {
    const categories = exportCategories(false, [BULK_MAKEUP_CATEGORY.MissingCheckOut, BULK_MAKEUP_CATEGORY.AllMissing]);
    const params = upstream(bulkMakeupExportUrl("2026-11", categories, [GROUP])!);
    expect(params.getAll("Categories")).toEqual(["1", "3"]);
    expect(params.getAll("AttendanceGroupIds")).toEqual([GROUP]);
  });

  it("一类都没选时不给链接，BFF 也挡住缺分类的请求——后端把空分类当成全部", () => {
    expect(bulkMakeupExportUrl("2026-11", exportCategories(false, []), [])).toBeNull();
    expect(parseExportSearch(new URL("https://app.local/api/export?kind=bulk-makeup&code=2026-11")).success).toBe(false);
  });
});

describe("groupSkips", () => {
  it("按原因分组计数，按原因顺序，没有的原因不列", () => {
    const groups = groupSkips([
      { row: 3, reason: 3 },
      { row: 4, reason: 1 },
      { row: 5, reason: 3 },
    ]);
    expect(groups.map((group) => [group.reason, group.items.map((item) => item.row)])).toEqual([
      [1, [4]],
      [3, [3, 5]],
    ]);
  });
});

describe("canImport", () => {
  const file = new File(["a"], "a.xlsx");
  const other = new File(["b"], "b.xlsx");
  const ok: PreviewDto = { cards: 2, people: 1, days: 1, skipped: [], errors: [] };
  it.each<[string, PreviewDto | null, File | null, File | null, boolean]>([
    ["预览通过", ok, file, file, true],
    ["还没预览", null, null, file, false],
    ["有错误整份不导", { ...ok, errors: [{ row: 2, message: "x" }] }, file, file, false],
    ["没有要补的卡", { ...ok, cards: 0 }, file, file, false],
    ["换了文件要重新预览", ok, file, other, false],
  ])("%s", (_, preview, previewedFile, current, expected) => {
    expect(canImport(preview, previewedFile, current)).toBe(expected);
  });
});
