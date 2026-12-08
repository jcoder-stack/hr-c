import { afterEach, describe, expect, it, vi } from "vitest";
import { isRowDeletable, warnIfUnpaged } from "@/components/abp/table/use-abp-table";

const listKey = () => ["/api/attendance/things"] as const;

afterEach(() => vi.restoreAllMocks());

describe("warnIfUnpaged", () => {
  it("一页收到的行数超过 MaxResultCount 时喊出来", () => {
    const error = vi.spyOn(console, "error").mockImplementation(() => {});

    warnIfUnpaged(188, 10, listKey);

    expect(error).toHaveBeenCalledOnce();
    expect(error.mock.calls[0][0]).toContain("/api/attendance/things");
  });

  it("正好一整页不算越界——满页是分页的常态，不是全量取回", () => {
    const error = vi.spyOn(console, "error").mockImplementation(() => {});

    warnIfUnpaged(10, 10, listKey);

    expect(error).not.toHaveBeenCalled();
  });
});

describe("isRowDeletable", () => {
  const manualTag = { id: "a", source: 0 };
  const weComTag = { id: "b", source: 1 };
  const notFromWeCom = (tag: { source: number }) => tag.source === 0;

  it("行级判定只能在表级许删时收窄，没给行级判定时沿用表级结论", () => {
    const cases: [string, boolean, typeof manualTag, typeof notFromWeCom | undefined, boolean][] = [
      ["行级判定为假的行不出删除项", true, weComTag, notFromWeCom, false],
      ["行级判定为真的行照常", true, manualTag, notFromWeCom, true],
      ["表级不许删时，判定为真也不出删除项", false, manualTag, notFromWeCom, false],
      ["没给行级判定、表级许删", true, weComTag, undefined, true],
      ["没给行级判定、表级不许删", false, weComTag, undefined, false],
    ];
    for (const [label, tableAllows, row, rowCheck, expected] of cases) {
      expect(isRowDeletable(tableAllows, row, rowCheck), label).toBe(expected);
    }
  });
});
