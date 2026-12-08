import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Fragment, type ReactNode, useMemo } from "react";
import { calendarWeeks } from "@/components/attendance/time";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { cn } from "@/lib/utils";

/** 日历列序固定周一到周日，与 .NET 的周日起始编号无关，故单独列一份而不是重排 `WEEKDAY_KEYS`。 */
export const CALENDAR_WEEKDAY_KEYS = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"].map(
  (name) => `App::Weekday:${name}`,
);

/** 日历格与图例共用的圆点：颜色由调用方按 status-* token 传入，两处不会各配一版色。 */
export function CalendarDot(props: { className?: string }) {
  return (
    <span aria-hidden className={cn("size-2 shrink-0 rounded-full border", props.className)} />
  );
}

/** 图例样本用小方格而不是圆点：格子靠底色区分，圆点太小，淡底之间看不出差别。 */
export function CalendarSwatch(props: { className?: string }) {
  return <span aria-hidden className={cn("size-4 shrink-0 rounded-sm border", props.className)} />;
}

/**
 * 周一起始的日历网格：表头 + 整周格子，区间外的空位仍占格，否则整月会错位。
 * 每格画什么交给 `renderDay`，本组件只管排布。
 */
export function CalendarGrid(props: {
  weekdayKeys: readonly string[];
  from: string;
  to: string;
  renderDay: (date: string) => ReactNode;
  onLeave?: () => void;
}) {
  const L = useLocalization();
  const weeks = useMemo(() => calendarWeeks(props.from, props.to), [props.from, props.to]);

  return (
    <div className="space-y-2" onMouseLeave={props.onLeave}>
      <div className="grid grid-cols-7 gap-1 text-xs text-muted-foreground">
        {props.weekdayKeys.map((key) => (
          <div key={key} className="px-2">
            {L(key)}
          </div>
        ))}
      </div>

      <div className="grid grid-cols-7 gap-1">
        {weeks.map((week, weekIndex) =>
          week.map((date, columnIndex) =>
            date === null ? (
              <div key={`empty-${weekIndex}-${columnIndex}`} aria-hidden />
            ) : (
              <Fragment key={date}>{props.renderDay(date)}</Fragment>
            ),
          ),
        )}
      </div>
    </div>
  );
}

/**
 * 一个日历格：日号 + 可选的一行标签 + 可选的次要行 + 可选右上圆点，底色由调用方按语义给。
 * `tooltip` 用取值函数而不是节点，没有它时连 Tooltip 外壳都不挂。
 */
export function DayCell(props: {
  date: string;
  ariaLabel: string;
  label?: string;
  secondary?: string;
  /** 第三行，不截断、可换行；传它的日历要配 `tall`。 */
  extra?: string;
  /** 整个日历里有格子会长高时，所有格子一起改成「至少 h-20、同一行等高」；不传时固定 h-20。 */
  tall?: boolean;
  /** 给压在底边的角标留出一行，格子长高后不盖住正文。 */
  reserveBottom?: boolean;
  fill?: string;
  dotClassName?: string;
  className?: string;
  /** 次要行默认是 muted；旷工来源这类要跟着结论一起变红时由调用方指定。 */
  secondaryClassName?: string;
  /** 正在复核的那一天：日历与抽屉同时开着，格子要指得出「改的是这天」。 */
  selected?: boolean;
  onClick?: () => void;
  onHover?: () => void;
  overlay?: ReactNode;
  /** 日期右侧的小标（如加班时长），与日期同一行排布，窄格子里也不会盖住日期；有它时不画圆点。 */
  corner?: ReactNode;
  tooltip?: () => ReactNode;
}) {
  const cell = (
    <button
      type="button"
      onClick={props.onClick}
      onMouseEnter={props.onHover}
      aria-label={props.ariaLabel}
      className={cn(
        "relative flex w-full flex-col items-start gap-1 rounded-md border border-transparent p-2 text-left",
        props.tall ? "min-h-20" : "h-20",
        props.reserveBottom ? "pb-7" : undefined,
        "hover:border-border focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none",
        props.fill,
        props.selected ? "ring-2 ring-ring" : undefined,
        props.className,
      )}
    >
      <span className={cn("flex w-full items-center justify-between gap-1", props.tall && "flex-wrap")}>
        <span className="text-base tabular-nums">{props.date.slice(8, 10)}</span>
        {props.corner ??
          (props.dotClassName === undefined ? null : <CalendarDot className={props.dotClassName} />)}
      </span>
      {props.label === undefined ? null : (
        <span className="line-clamp-1 text-xs break-words opacity-80">{props.label}</span>
      )}
      {props.secondary === undefined ? null : (
        <span
          className={cn(
            "line-clamp-1 text-xs tabular-nums",
            props.secondaryClassName ?? "text-muted-foreground",
          )}
        >
          {props.secondary}
        </span>
      )}
      {props.extra === undefined ? null : (
        <span className="text-xs break-words text-status-info tabular-nums">{props.extra}</span>
      )}
      {props.overlay}
    </button>
  );

  if (props.tooltip === undefined) return cell;

  // 布局的 TooltipProvider 为侧栏图标调成 0 延迟，日历三十多个格子扫过去会连环弹，这里单独放慢
  return (
    <Tooltip delayDuration={200}>
      <TooltipTrigger asChild>{cell}</TooltipTrigger>
      {/*
        浮层里放的是当天数据而不是控件标签，原语默认的 bg-foreground 深底在亮色主题下像个反相色块，
        这里换成浮层面。Arrow 的颜色写死在原语类名里、也没有 prop 或变量可改，不 fork 就只能隐藏它。
      */}
      <TooltipContent className="border border-border bg-popover text-popover-foreground shadow-md [&>svg]:hidden">
        {props.tooltip()}
      </TooltipContent>
    </Tooltip>
  );
}
