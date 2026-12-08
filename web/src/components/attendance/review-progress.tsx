import { cn } from "@/lib/utils";

/**
 * 复核进度：细条加「已处理 / 共」。周期工作台的待办清单与一线工作台的综合标签共用，两处读法一致。
 * 全部处理完条变成功色；`total` 为 0 由调用方决定显示什么。
 */
export function ReviewProgress(props: { done: number; total: number; className?: string }) {
  const { done, total } = props;
  const ratio = total > 0 ? Math.min(done / total, 1) : 0;
  const complete = total > 0 && done >= total;
  return (
    <span className={cn("inline-flex items-center gap-2 whitespace-nowrap", props.className)}>
      <span className="h-1.5 w-20 overflow-hidden rounded-full bg-muted" aria-hidden>
        <span
          className={cn("block h-full rounded-full", complete ? "bg-status-success" : "bg-primary")}
          style={{ width: `${ratio * 100}%` }}
        />
      </span>
      <span className="min-w-14 tabular-nums text-muted-foreground">
        {done} / {total}
      </span>
    </span>
  );
}

/** 进度格是进入详情的入口：箭头紧跟在进度后面，整块可点。待办清单与一线工作台共用。 */
export const ROW_ENTRY =
  "-mx-2 inline-flex items-center gap-3 whitespace-nowrap rounded-md px-2 py-1 hover:bg-muted hover:no-underline [&>svg]:shrink-0 [&>svg]:text-muted-foreground hover:[&>svg]:text-foreground";
