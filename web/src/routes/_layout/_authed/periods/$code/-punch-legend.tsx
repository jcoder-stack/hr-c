import type { Localize } from "@jcoder-stack/abp-react/react";
import type { ReactNode } from "react";
import { CalendarSwatch } from "@/components/attendance/calendar-grid";
import { cn } from "@/lib/utils";
import { SHIFT_TAG_CLASS } from "@/routes/_layout/_authed/periods/$code/-punch-day-cell";
import type { DayShift, ScheduleDiff } from "@/routes/_layout/_authed/periods/$code/-punch-shifts";

/** 打卡视角的图例项；个人日历与个人排班弹窗共用，点亮 / 变淡的口径只有这一份。 */
export type PunchLegendKey = "day" | "night" | "unpaired" | "diff";

export function punchLegendKeys(shift: DayShift, diff: ScheduleDiff | null): PunchLegendKey[] {
  const keys: PunchLegendKey[] = [];
  if (shift.label) keys.push(shift.label);
  if (shift.unpaired.length > 0) keys.push("unpaired");
  if (diff) keys.push("diff");
  return keys;
}

/** 选了图例：不命中任何一项的天变淡（多项之间是「或」）；没选图例又开着排班对比：一样的天变淡，只让不一样的跳出来。 */
export function punchDimmed(
  filter: ReadonlySet<string>,
  keys: PunchLegendKey[],
  compare: boolean,
  diff: ScheduleDiff | null,
): boolean {
  if (filter.size > 0) return !keys.some((key) => filter.has(key));
  return compare && diff === null;
}

/** 打卡视角的图例：日班、夜班、未配对，开着排班对比再加「与排班不同」。 */
export function punchLegendItems(L: Localize, compare: boolean): [PunchLegendKey, ReactNode, string][] {
  return [
    ["day", <CalendarSwatch key="day" className={SHIFT_TAG_CLASS.day} />, L("App::LegendDayShift")],
    ["night", <CalendarSwatch key="night" className={SHIFT_TAG_CLASS.night} />, L("App::LegendNightShift")],
    ["unpaired", <CalendarSwatch key="unpaired" className="border-dashed" />, L("App::LegendUnpaired")],
    ...(compare
      ? [
          [
            "diff",
            <CalendarSwatch key="diff" className="ring-1 ring-status-error" />,
            L("App::LegendScheduleDiff"),
          ] as [PunchLegendKey, ReactNode, string],
        ]
      : []),
  ];
}

export function LegendButton(props: {
  active: boolean;
  onToggle: () => void;
  swatch: ReactNode;
  label: string;
}) {
  return (
    <button
      type="button"
      aria-pressed={props.active}
      onClick={props.onToggle}
      className={cn(
        "flex items-center gap-1.5 rounded-md border px-2 py-0.5",
        props.active
          ? "border-ring bg-accent text-accent-foreground"
          : "border-transparent hover:border-border",
      )}
    >
      {props.swatch}
      {props.label}
    </button>
  );
}
