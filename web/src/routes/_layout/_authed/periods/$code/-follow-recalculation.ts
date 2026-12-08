import { useLocalization } from "@jcoder-stack/abp-react/react";
import {
  type Query,
  type QueryClient,
  type QueryKey,
  QueryObserver,
  type QueryObserverOptions,
  type QueryObserverResult,
  useQueryClient,
} from "@tanstack/react-query";
import { useCallback } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey,
  getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryOptions,
} from "@/api/endpoints/period-summary/period-summary";
import type {
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  JcStackAttendanceSettlementEmployeePeriodViewDto as PeriodViewDto,
} from "@/api/models";

// 后台作业每 5 秒才取一次队列，再加上核算本身；超过半分钟多半是排队或失败，不再占着提示
const POLL_INTERVAL_MS = 2_000;
const POLL_TIMEOUT_MS = 30_000;

/** 考勤接口的查询：一次纠正影响的列表没有共同前缀，只能按接口前缀收。 */
export function isAttendanceQuery(query: Query) {
  const [path] = query.queryKey;
  return typeof path === "string" && path.startsWith("/api/attendance/");
}

function stampsInRange(days: DayDto[], from: string, to: string) {
  return new Map(
    days
      .filter((day) => day.date !== undefined && day.date >= from && day.date <= to)
      .map((day) => [day.date, day.calculatedAtUtc ?? null]),
  );
}

/**
 * 纠正覆盖的日子里有一天换了核算时间，就说明重算已落地：一次作业的日结果与月度汇总在同一事务里提交。
 * 不比数字，因为重算后数字可能本来就不变；日行增减也算，按打卡匹配班次的组重算时可能增删排班。
 */
export function recalculationLanded(before: DayDto[], after: DayDto[], from: string, to: string) {
  const previous = stampsInRange(before, from, to);
  const current = stampsInRange(after, from, to);
  if (previous.size !== current.size) return true;
  for (const [date, stamp] of current) {
    if (!previous.has(date) || previous.get(date) !== stamp) return true;
  }
  return false;
}

/**
 * 订阅一个查询并定时重取，直到 `settled` 成立或超时；返回是否等到了。
 * 用独立的 QueryObserver 而不是组件里的 `refetchInterval`：组件卸载（关抽屉、换页面）后还要继续等。
 * 重取结果写进同一份缓存，页面上用这个查询的组件跟着更新。标签页切到后台也不停，否则回来前列表都是旧的。
 */
export function waitForQuery<TData>(
  queryClient: QueryClient,
  options: QueryObserverOptions<TData, unknown, TData, TData, QueryKey>,
  settled: (data: TData) => boolean,
  { intervalMs = POLL_INTERVAL_MS, timeoutMs = POLL_TIMEOUT_MS } = {},
) {
  return new Promise<boolean>((resolve) => {
    const observer = new QueryObserver(queryClient, {
      ...options,
      staleTime: 0,
      refetchInterval: intervalMs,
      refetchIntervalInBackground: true,
    });
    const finish = (result: boolean) => {
      clearTimeout(timer);
      unsubscribe();
      resolve(result);
    };
    const check = ({ data }: QueryObserverResult<TData, unknown>) => {
      if (data !== undefined && settled(data)) finish(true);
    };
    const timer = setTimeout(() => finish(false), timeoutMs);
    const unsubscribe = observer.subscribe(check);
    check(observer.getCurrentResult());
  });
}

/**
 * 包住一次会触发后台重算的写操作：写成功就返回，不挡着关抽屉；重算落地后个人视图自动更新，
 * 背后的列表与统计一并作废。抽屉关掉或换了页面也会跟到底，否则关得快的人看到的还是旧数字。
 */
export function useFollowRecalculation(periodCode: string, employeeId: string) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  return useCallback(
    async <T extends { dateFrom?: string; dateTo?: string }>(pendingKey: string, write: () => Promise<T>) => {
      const queryKey = getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(periodCode, employeeId);
      // 基线必须在写之前取：作业可能赶在写操作返回前就跑完
      const before = queryClient.getQueryData<PeriodViewDto>(queryKey)?.days ?? [];
      const result = await write();
      const toastId = toast.loading(L(pendingKey));
      void waitForQuery<PeriodViewDto>(
        queryClient,
        getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryOptions(periodCode, employeeId),
        (view) => recalculationLanded(before, view.days ?? [], result.dateFrom ?? "", result.dateTo ?? ""),
      ).then(async (landed) => {
        if (landed) toast.success(L("App::RecalculationDone"), { id: toastId });
        else toast.info(L("App::RecalculationSlow"), { id: toastId });
        await queryClient.invalidateQueries({ predicate: isAttendanceQuery });
      });
      return result;
    },
    [L, queryClient, periodCode, employeeId],
  );
}
