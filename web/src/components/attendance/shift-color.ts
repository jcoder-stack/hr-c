import { useMemo } from "react";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";

/** 班次分类色的个数，与后端 `AttendanceConsts.ShiftColorCount`、styles.css 的 `--shift-1..8` 一致。 */
export const SHIFT_COLOR_COUNT = 8;

export const SHIFT_COLORS = Array.from({ length: SHIFT_COLOR_COUNT }, (_, i) => i + 1);

/** 分类色是静态类名，Tailwind 才扫得到。 */
const SHIFT_COLOR_CLASS: Record<number, string> = {
  1: "bg-shift-1 text-shift-1-foreground",
  2: "bg-shift-2 text-shift-2-foreground",
  3: "bg-shift-3 text-shift-3-foreground",
  4: "bg-shift-4 text-shift-4-foreground",
  5: "bg-shift-5 text-shift-5-foreground",
  6: "bg-shift-6 text-shift-6-foreground",
  7: "bg-shift-7 text-shift-7-foreground",
  8: "bg-shift-8 text-shift-8-foreground",
};

/** 班次的固定颜色；没有颜色（或班次已删）时是中性灰底。 */
export function shiftColorClass(color: number | null | undefined): string {
  return (color && SHIFT_COLOR_CLASS[color]) || "bg-muted text-foreground";
}

const ALL_SHIFTS = { MaxResultCount: 1000 };

/** 班次 id → 颜色序号，与班次下拉同一条查询。 */
export function useShiftColors(): Map<string, number> {
  const { data } = useGetApiAttendanceShifts(ALL_SHIFTS);
  return useMemo(() => new Map((data?.items ?? []).map((shift) => [shift.id ?? "", shift.colorIndex ?? 0])), [data]);
}
