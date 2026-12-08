import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementPeriodDayOvertimeDto as OvertimeDetailDto,
  JcStackAttendanceSettlementEmployeePeriodSummaryDto as SummaryDto,
} from "@/api/models";
import { CORRECTED_METRICS } from "@/components/attendance/corrections";
import { OVERTIME_ROUNDING_CHOICES } from "@/routes/_layout/_authed/attendance-groups/-group-form";
import { ROUNDING_MODE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";

/**
 * 这个人这个月要不要摆出「加班」。日行不带所在组的开关，关着开关的组每天加班恒为 0，
 * 所以按这个月确有加班来认：整月卡片、逐日表格与当日详情用同一条口径，不会一处有一处没有。
 */
export function periodShowsOvertime(summary: SummaryDto | undefined, days: DayDto[]): boolean {
  return (
    (summary?.overtimeMinutes ?? 0) > 0 ||
    days.some((day) => (day.overtimeMinutes ?? 0) > 0 || (day.overtimeReview?.effectiveMinutes ?? 0) > 0)
  );
}

const OVERTIME_METRIC: (typeof CORRECTED_METRICS)[number] = {
  key: "App::DayOvertimeMinutes",
  effective: (day) => day.overtimeMinutes,
  raw: (day) => day.rawFigures?.overtimeMinutes,
};

/** 逐日表格与当日详情的核算项：要摆加班时排在四项判定之后。 */
export function dayFigureMetrics(showOvertime: boolean): (typeof CORRECTED_METRICS)[number][] {
  return showOvertime ? [...CORRECTED_METRICS, OVERTIME_METRIC] : CORRECTED_METRICS;
}

export interface OvertimeSpanText {
  start: string;
  end: string;
  /** 时段结束在这一天之后（跨零点），展示时要标「次日」。 */
  endNextDay: boolean;
}

export interface OvertimeBreakdown {
  spans: OvertimeSpanText[];
  measuredMinutes: number;
  /** 「精确到」那一项的词条；不在四种选择里的旧步长带分钟数作参数。 */
  precision: { key: string; arg?: number };
  /** 取整方式词条；不取整时没有方式可说。 */
  modeKey?: string;
  capMinutes?: number;
  /** 起步分钟：当天加班不足这个数记 0。 */
  minimumMinutes?: number;
  /** 取整容忍：离下一档差这么多分钟以内算满；只在有取整方式时有意义。 */
  toleranceMinutes?: number;
}

/** 当天加班的来历，按后端核算时记下的时段与规则原样转述，不在前端重算。没有计入加班的时段时不展示。 */
export function overtimeBreakdown(
  detail: OvertimeDetailDto | null | undefined,
  date: string,
): OvertimeBreakdown | null {
  const spans = detail?.spans ?? [];
  if (!detail || spans.length === 0) return null;
  const step = detail.roundingMinutes ?? 0;
  const choice = OVERTIME_ROUNDING_CHOICES.find((c) => Number(c.value) === step);
  return {
    spans: spans.map((span) => ({
      start: (span.startLocal ?? "").slice(11, 16),
      end: (span.endLocal ?? "").slice(11, 16),
      endNextDay: (span.endLocal ?? "").slice(0, 10) > date,
    })),
    measuredMinutes: detail.measuredMinutes ?? 0,
    precision: choice ? { key: choice.key } : { key: "App::OvertimeRoundingOther", arg: step },
    modeKey:
      step > 0 && detail.roundingMode != null ? ROUNDING_MODE_KEYS[detail.roundingMode] : undefined,
    capMinutes: detail.dailyCapMinutes ?? undefined,
    minimumMinutes: detail.minimumMinutes ?? undefined,
    toleranceMinutes: step > 0 ? (detail.roundingToleranceMinutes ?? undefined) : undefined,
  };
}
