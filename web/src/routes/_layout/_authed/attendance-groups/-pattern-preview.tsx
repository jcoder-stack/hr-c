import { useLocalization } from "@jcoder-stack/abp-react/react";
import { shiftColorClass, useShiftColors } from "@/components/attendance/shift-color";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import { FormCard } from "@/components/form/form-card";
import { cn } from "@/lib/utils";
import {
  mondayOf,
  previewWeeks,
  previewWindowWeeks,
  restDaysLabel,
  WEEKDAYS_UI,
  type WorkPatternValue,
} from "@/routes/_layout/_authed/attendance-groups/-group-form";
import { shiftCellName } from "@/routes/_layout/_authed/attendance-groups/-group-overview";

export function patternSummary(L: ReturnType<typeof useLocalization>, pattern: WorkPatternValue): string {
  if (pattern.type === "2") {
    const workdays = pattern.sequence.filter((id) => id).length;
    return L("App::PatternSummary:Cycle", pattern.sequence.length, workdays);
  }
  const workdays = 7 - pattern.restDays.length;
  if (pattern.type === "1") {
    return L(
      "App::PatternSummary:Alternating",
      restDaysLabel(L, pattern.restDays),
      restDaysLabel(L, pattern.altRestDays),
    );
  }
  if (pattern.type === "3") {
    return L(
      "App::PatternSummary:Rotation",
      pattern.sequence.filter((id) => id).length,
      Number.isNaN(pattern.rotationWeeks) ? "?" : pattern.rotationWeeks,
      restDaysLabel(L, pattern.restDays),
    );
  }
  return L("App::PatternSummary:Weekly", workdays, restDaysLabel(L, pattern.restDays));
}

export function usePatternWeeks(pattern: WorkPatternValue) {
  const timeZone = useTenantTimeZone();
  return previewWeeks(pattern, mondayOf(todayIso(timeZone)), previewWindowWeeks(pattern));
}

/** 班次名块，颜色是班次自己的：与排班表、预览格、图例同色。 */
export function ShiftChip(props: { shiftId: string; name: string }) {
  const colors = useShiftColors();
  return (
    <span className={cn("inline-block rounded px-2 py-0.5 text-xs", shiftColorClass(colors.get(props.shiftId)))}>
      {shiftCellName(props.name)}
    </span>
  );
}

/** 规则本身看不出实际效果，展开几周让 HR 对着日历核对；格子只放班次名，时段在图例里。 */
export function PatternGrid(props: {
  rows: ReturnType<typeof usePatternWeeks>;
  /** 班次名（缺失时回落到编码）。 */
  shiftNames: Record<string, string>;
  /** 悬停 title 用的完整标签，含编码。 */
  shiftLabels: Record<string, string>;
}) {
  const L = useLocalization();
  const colors = useShiftColors();
  const used = [...new Set(props.rows.flatMap((row) => row.days).filter((id): id is string => !!id))];
  const hasRest = props.rows.some((row) => row.days.some((id) => !id));
  return (
    <div className="space-y-2">
      <div className="overflow-x-auto">
        <div className="grid min-w-96 grid-cols-[auto_repeat(7,minmax(0,1fr))] gap-1 text-center text-sm">
          <span aria-hidden />
          {WEEKDAYS_UI.map((day) => (
            <span key={day.dow} className="py-1 text-xs text-muted-foreground">
              {L(day.key)}
            </span>
          ))}

          {props.rows.map((row) => (
            <div key={row.weekStart} className="contents">
              <span className="self-center pr-2 text-xs text-muted-foreground tabular-nums">
                {row.weekStart.slice(5)}
              </span>
              {row.days.map((shiftId, index) => (
                <span
                  // 一周七格的位置就是它的身份，星期几不会变
                  key={`${row.weekStart}-${index}`}
                  className={cn(
                    "flex min-h-8 items-center justify-center rounded px-1 py-1",
                    shiftId ? shiftColorClass(colors.get(shiftId)) : "bg-muted text-muted-foreground",
                  )}
                  title={shiftId ? (props.shiftLabels[shiftId] ?? shiftId) : undefined}
                >
                  <span className="line-clamp-2 leading-tight">
                    {shiftId ? shiftCellName(props.shiftNames[shiftId] ?? shiftId) : L("App::Rest")}
                  </span>
                </span>
              ))}
            </div>
          ))}
        </div>
      </div>

      <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground">
        {used.map((id) => (
          <span key={id} className="inline-flex items-center gap-1.5">
            <i aria-hidden className={cn("inline-block size-3 rounded-sm", shiftColorClass(colors.get(id)))} />
            {props.shiftNames[id] ?? id}
          </span>
        ))}
        {hasRest && (
          <span className="inline-flex items-center gap-1.5">
            <i aria-hidden className="inline-block size-3 rounded-sm bg-muted" />
            {L("App::Rest")}
          </span>
        )}
      </div>
    </div>
  );
}

/** 编辑态的预览卡：跟着表单当场变。 */
export function PatternPreview(props: {
  pattern: WorkPatternValue;
  shiftNames: Record<string, string>;
  shiftLabels: Record<string, string>;
}) {
  const L = useLocalization();
  const rows = usePatternWeeks(props.pattern);
  return (
    <FormCard title={L("App::PatternPreview")} description={L("App::PatternPreviewHint")}>
      <PatternGrid rows={rows} shiftNames={props.shiftNames} shiftLabels={props.shiftLabels} />
      <p className="text-sm text-muted-foreground">{patternSummary(L, props.pattern)}</p>
    </FormCard>
  );
}
