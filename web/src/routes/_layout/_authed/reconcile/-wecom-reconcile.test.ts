import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementWeComReconcileCellStatus as Status } from "@/api/models";
import { CELL_STATUS, diffRows } from "@/routes/_layout/_authed/reconcile/-wecom-reconcile";

const cell = (column: string, status: Status, theirs: number | null, ours: number | null) => ({
  column,
  unit: "天",
  status,
  theirText: theirs == null ? "abc" : String(theirs),
  theirs,
  ours,
});

describe("diffRows", () => {
  it("keeps only cells that do not match, ordered by report column then by the size of the gap", () => {
    const rows = diffRows(
      [
        {
          account: "a",
          cells: [
            cell("迟到次数", CELL_STATUS.Differ, 1, 2),
            cell("应出勤天数", CELL_STATUS.NotComparedSettlement, null, null),
          ],
        },
        {
          account: "b",
          cells: [cell("迟到次数", CELL_STATUS.Differ, 5, 1), cell("应出勤天数", CELL_STATUS.Unreadable, null, 22)],
        },
      ],
      ["应出勤天数", "迟到次数"],
    );

    expect(rows.map((r) => [r.account, r.cell.column, r.gap])).toEqual([
      ["b", "应出勤天数", null],
      ["b", "迟到次数", -4],
      ["a", "迟到次数", 1],
    ]);
  });
});
