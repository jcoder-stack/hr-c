import { useQueryClient } from "@tanstack/react-query";
import { useLocation } from "@tanstack/react-router";
import { createContext, type ReactNode, useCallback, useContext, useEffect, useState } from "react";
import { cellTrigger } from "@/components/attendance/cell-trigger";
import { cn } from "@/lib/utils";
import type { DayFocus } from "@/routes/_layout/_authed/periods/-day-calendar";
import { EmployeePeriodSheet } from "@/routes/_layout/_authed/periods/$code/-employee-period-view";
import { isAttendanceQuery } from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";

type Target = { code: string; employeeId: string; date?: string; name?: string; focus?: DayFocus };

const OpenContext = createContext<((target: Target) => void) | null>(null);

/**
 * 列表点姓名在弹层里看这个人的整月，不离开列表。跳页再返回会把列表的筛选、分页、排序全部丢掉，
 * HR 筛完一批人逐个点开看时每次都要重新筛。
 *
 * 挂在已登录外壳上，列定义留在模块级也能拿到打开函数。从弹层里的链接去了别的页面就算关闭，
 * 回到原页面不会重新弹出。
 */
export function EmployeePeriodPopupProvider(props: { children: ReactNode }) {
  const pathname = useLocation({ select: (location) => location.pathname });
  const queryClient = useQueryClient();
  const [target, setTarget] = useState<(Target & { pathname: string }) | null>(null);
  if (target !== null && target.pathname !== pathname) setTarget(null);
  const open = useCallback((next: Target) => setTarget({ ...next, pathname }), [pathname]);

  // 写操作散在弹层的各个子组件里，从 MutationCache 统一得知，等弹层结束（关闭或跳走）才刷新；
  // 只是看一眼不刷新，免得逐个看人时反复重取大列表。纠正的后台重算由 useFollowRecalculation 跟到底。
  const isOpen = target !== null;
  useEffect(() => {
    if (!isOpen) return;
    let changed = false;
    const unsubscribe = queryClient.getMutationCache().subscribe((event) => {
      if (event.type === "updated" && event.action.type === "success") changed = true;
    });
    return () => {
      unsubscribe();
      if (changed) void queryClient.invalidateQueries({ predicate: isAttendanceQuery });
    };
  }, [isOpen, queryClient]);

  return (
    <OpenContext.Provider value={open}>
      {props.children}
      <EmployeePeriodSheet
        key={target ? `${target.employeeId}|${target.date ?? ""}|${target.focus ?? ""}` : "closed"}
        code={target?.code ?? ""}
        employeeId={target?.employeeId ?? null}
        initialDate={target?.date}
        initialFocus={target?.focus}
        title={target?.name}
        onOpenChange={(isOpen) => {
          if (!isOpen) setTarget(null);
        }}
      />
    </OpenContext.Provider>
  );
}

/** 姓名或「当日详情」入口：带 date 时打开后直接展开那天的当日详情。 */
export function EmployeePeriodLink(props: {
  code: string;
  employeeId: string;
  date?: string;
  name?: string | null;
  className?: string;
  /** 只放图标时给读屏与悬停提示用的文字。 */
  label?: string;
  /** 铺满所在单元格，列要配 `CELL_TRIGGER_META`。 */
  fill?: boolean;
  /** 打开后先点亮汇总卡的这一项。 */
  focus?: DayFocus;
  children: ReactNode;
}) {
  const open = useContext(OpenContext);
  return (
    <button
      type="button"
      aria-label={props.label}
      title={props.label}
      data-cell-trigger={props.fill ? "" : undefined}
      className={cn("text-left underline-offset-4 hover:underline", props.fill && cellTrigger.className, props.className)}
      onClick={() =>
        open?.({
          code: props.code,
          employeeId: props.employeeId,
          date: props.date || undefined,
          name: props.name ?? undefined,
          focus: props.focus,
        })
      }
    >
      {props.children}
    </button>
  );
}
