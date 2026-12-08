import type {
  JcStackAttendanceSettlementWeComReconcileCellDto as Cell,
  JcStackAttendanceSettlementWeComReconcilePersonDto as Person,
} from "@/api/models";

/** 后端 WeComReconcileCellStatus。 */
export const CELL_STATUS = {
  Agree: 0,
  Differ: 1,
  NotComparedSettlement: 2,
  Unreadable: 3,
} as const;

export type DiffRow = {
  id: string;
  employeeId?: string | null;
  account?: string | null;
  name?: string | null;
  department?: string | null;
  cell: Cell;
  /** 系统 − 企微；企微那格不是数字时为空。 */
  gap: number | null;
};

/** 一人一列一行，只留对不上的格子（不一致、企微那格读不了）；全勤推定不比的打卡列不算差异。
 *  按列在月报里的顺序排，同一列里差得多的在前，HR 先看大的。 */
export function diffRows(people: Person[], columnOrder: string[]): DiffRow[] {
  const order = new Map<string | null | undefined, number>(columnOrder.map((key, i) => [key, i]));
  const rows: DiffRow[] = [];
  for (const person of people) {
    for (const cell of person.cells ?? []) {
      if (cell.status !== CELL_STATUS.Differ && cell.status !== CELL_STATUS.Unreadable) continue;
      rows.push({
        id: `${person.account}|${cell.column}`,
        employeeId: person.employeeId,
        account: person.account,
        name: person.name,
        department: person.department,
        cell,
        gap: cell.theirs == null || cell.ours == null ? null : round2(cell.ours - cell.theirs),
      });
    }
  }
  return rows.sort(
    (a, b) =>
      (order.get(a.cell.column) ?? 99) - (order.get(b.cell.column) ?? 99) ||
      Math.abs(b.gap ?? Number.POSITIVE_INFINITY) - Math.abs(a.gap ?? Number.POSITIVE_INFINITY) ||
      (a.account ?? "").localeCompare(b.account ?? ""),
  );
}

function round2(n: number): number {
  return Math.round(n * 100) / 100;
}

/** 数字最多两位小数，去掉尾随 0：7.50 → 7.5，22.00 → 22。 */
export function formatNumber(n: number | null | undefined): string {
  if (n == null) return "";
  return String(round2(n));
}
