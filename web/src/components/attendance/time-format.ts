import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useCallback } from "react";
import { formatHours, formatMinutes, REQUEST_MINUTE_KEYS } from "@/components/attendance/time";

/** 绑定了单位词条的时长格式化函数。`formatMinutes` 刻意不认 i18n，单位只在这里取一次，
 *  免得每个调用点自己拼「小时 / 分」。 */
export function useDurationFormat() {
  const L = useLocalization();
  return useCallback(
    (minutes: number | null | undefined) =>
      formatMinutes(minutes, { hour: L("App::UnitHour"), minute: L("App::UnitMinute") }),
    [L],
  );
}

/** 请假、外出、出差时长用的格式化：按小时带小数。 */
export function useHoursFormat() {
  const L = useLocalization();
  return useCallback(
    (minutes: number | null | undefined) => formatHours(minutes, L("App::UnitHour")),
    [L],
  );
}

/** 按逐日指标的词条键选格式：申请时长按小时小数，其余（工时、迟到、早退、旷工、加班）照旧。 */
export function useMetricFormat() {
  const duration = useDurationFormat();
  const hours = useHoursFormat();
  return useCallback(
    (key: string, minutes: number | null | undefined) =>
      REQUEST_MINUTE_KEYS.has(key) ? hours(minutes) : duration(minutes),
    [duration, hours],
  );
}
