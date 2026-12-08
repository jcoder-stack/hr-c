import { describe, expect, it } from "vitest";
import { bulkDeleteNotice, partitionDeletable } from "@/components/abp/table/abp-bulk-delete";

describe("partitionDeletable", () => {
  it("行级判定为假的行计入跳过，没有 id 的行不进请求也不算跳过，没给判定时全部可删", () => {
    const notFromWeCom = (tag: { source: number }) => tag.source === 0;
    const rows = [{ id: "a", source: 0 }, { id: "b", source: 1 }, { source: 0 }, { id: "c", source: 0 }];
    expect(partitionDeletable(rows, notFromWeCom)).toEqual({ ids: ["a", "c"], skipped: 1 });
    expect(partitionDeletable([{ id: "a", source: 1 }])).toEqual({ ids: ["a"], skipped: 0 });
  });
});

describe("bulkDeleteNotice", () => {
  it("按删成、失败、跳过的组合给出结局", () => {
    const cases: [string, Parameters<typeof bulkDeleteNotice>, ReturnType<typeof bulkDeleteNotice>][] = [
      ["全部成功", [3, 0, 0], { kind: "success", key: "Crud:Deleted", args: [] }],
      ["全部失败", [3, 3, 0], { kind: "error", key: "Crud:OperationFailed", args: [] }],
      ["部分失败", [3, 1, 0], { kind: "warning", key: "Crud:BulkDeletePartialFailure", args: [2, 1] }],
      ["有跳过不报纯成功", [2, 0, 1], { kind: "warning", key: "Crud:BulkDeleteSkipped", args: [2, 0, 1] }],
      ["有跳过且一条没删成是错误", [2, 2, 1], { kind: "error", key: "Crud:BulkDeleteSkipped", args: [0, 2, 1] }],
      ["全部不可删", [0, 0, 2], { kind: "error", key: "Crud:BulkDeleteNoneDeletable", args: [2] }],
    ];
    for (const [label, args, expected] of cases) expect(bulkDeleteNotice(...args), label).toEqual(expected);
  });
});
