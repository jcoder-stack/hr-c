import { useCallback, useEffect, useRef, useState } from "react";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";

/** 巡检等待窗口：后台作业正常情况下几秒内写完快照，超过这个时长就当它没跑成。 */
const INSPECT_WAIT_MS = 60_000;

/** 周期数据与巡检快照的等待。巡检是后台作业，接口立刻返回、快照要等作业写完才出现：等待期内每 3 秒轮一次，
 *  直到时间戳与开始等待时记下的值不同。每段等待都带截止时刻——作业挂了不能让页面永远每 3 秒打一次请求。 */
export function usePeriodInspection(code: string) {
  const [wait, setWait] = useState<{ seenAt: string | null; deadline: number } | null>(null);
  const query = useGetApiAttendancePeriodsCode(code, {
    query: {
      refetchInterval: (periodQuery) => {
        if (periodQuery.state.status === "error") return false;
        const data = periodQuery.state.data;
        if (data == null || wait === null) return false;
        if ((data.inspectedAtUtc ?? null) !== wait.seenAt) return false;
        return Date.now() < wait.deadline ? 3000 : false;
      },
    },
  });
  const period = query.data;

  // beginWait 只在事件里读时间戳，进 useCallback 依赖会让进度卡的 onSettled 每次渲染换引用。
  const inspectedAtRef = useRef<string | null>(null);
  useEffect(() => {
    inspectedAtRef.current = period?.inspectedAtUtc ?? null;
  }, [period?.inspectedAtUtc]);

  const beginWait = useCallback(() => {
    setWait({ seenAt: inspectedAtRef.current, deadline: Date.now() + INSPECT_WAIT_MS });
  }, []);
  const cancelWait = useCallback(() => setWait(null), []);

  // 首访还没有任何快照时同样要等：只在没有等待段时开一段，否则超时后会被自己无限续期。
  useEffect(() => {
    if (wait === null && period !== undefined && period.inspectedAtUtc == null) beginWait();
  }, [wait, period, beginWait]);

  return { query, beginWait, cancelWait };
}
