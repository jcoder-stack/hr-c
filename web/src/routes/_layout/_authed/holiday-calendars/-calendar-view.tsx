import { PermissionGuard, useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { useBlocker, useNavigate } from "@tanstack/react-router";
import { ChevronLeft, ChevronRight, Trash2, Wand2 } from "lucide-react";
import { type ReactNode, useCallback, useEffect, useRef, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceHolidayCalendarsIdQueryKey,
  getGetApiAttendanceHolidayCalendarsQueryKey,
  postApiAttendanceHolidayCalendarsIdEntriesPreview,
  putApiAttendanceHolidayCalendarsIdEntries,
  usePutApiAttendanceHolidayCalendarsIdEntries,
} from "@/api/endpoints/holiday-calendar/holiday-calendar";
import { useGetApiAttendanceStatutoryHolidaysYear } from "@/api/endpoints/statutory-holiday/statutory-holiday";
import type {
  JcStackAttendancePolicyHolidayCalendarDto,
  JcStackAttendancePolicyHolidayEntryDto,
  JcStackAttendancePolicyHolidayEntryType,
} from "@/api/models";
import { SubmitCancelledError } from "@/components/abp/crud/abp-form-errors";
import { invalidateNextYearStatus } from "@/routes/_layout/_authed/holiday-calendars/-next-year-notice";
import { StatusBadge, type Status } from "@/components/abp/table/status-badge";
import {
  CALENDAR_WEEKDAY_KEYS,
  CalendarGrid,
  CalendarSwatch,
  DayCell,
} from "@/components/attendance/calendar-grid";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { isImpactEmpty, useConfirmImpact } from "@/components/attendance/config-impact-dialog";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { dayOfWeek, monthBounds, todayIso } from "@/components/attendance/time";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Label } from "@/components/ui/label";
import { Switch } from "@/components/ui/switch";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import {
  applyPrefill,
  applyRange,
  type EntryMap,
  HOLIDAY_ENTRY_TYPE_KEYS,
  initialMonth,
  planPrefill,
  type ExclusionSet,
  toEntryList,
  toEntryMap,
  toExclusionSet,
} from "@/routes/_layout/_authed/holiday-calendars/-calendar";
import {
  PrefillDialog,
  type PrefillItem,
} from "@/routes/_layout/_authed/holiday-calendars/-prefill-dialog";

/** 四种条目类型各占一档状态色，与右侧列表的 StatusBadge 同色，格子与列表能对上号。 */
const TYPE_STATUS: Record<number, Status> = { 0: "error", 1: "warning", 2: "info", 3: "success" };

const ENTRY_TYPE_FILL: Record<number, string> = {
  0: "bg-status-error/15 text-status-error",
  1: "bg-status-warning/15 text-status-warning",
  2: "bg-status-info/15 text-status-info",
  3: "bg-status-success/15 text-status-success",
};

const ENTRY_TYPES = [0, 1, 2, 3];

const MONTHS = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

const WEEKEND_FILL = "bg-muted/50";
const UNMARKED_FILL = "border-border border-dashed text-muted-foreground";
/** 被排除的日子：实线边框 + 前景色描边，与「还没填」的虚线拉开距离——
 *  它不是没填，是有人明确说过这天不是节假日。 */
const EXCLUDED_FILL = "border-foreground/40 text-foreground";

const CLEAR_BRUSH = "clear";

/**
 * 画笔选中态不叠底色，靠粗描边配同色外圈环撑出选中感，避免看着像没选中。
 * 文字色的 `data-[state=on]` 变体重复写两遍：toggle 原语的 outline 变体自带
 * `hover:text-accent-foreground`，与我们的选中态文字色同为「一个类 + 一个属性/伪类」的
 * 选择器优先级，胜负全看生成顺序；重复属性选择器把优先级提到三层，稳赢而不必 !important。
 */
const BRUSH_ON_CLASSES: Record<string, string> = {
  "0": "data-[state=on]:border-2 data-[state=on]:border-status-error data-[state=on]:data-[state=on]:text-status-error data-[state=on]:ring-2 data-[state=on]:ring-status-error/40",
  "1": "data-[state=on]:border-2 data-[state=on]:border-status-warning data-[state=on]:data-[state=on]:text-status-warning data-[state=on]:ring-2 data-[state=on]:ring-status-warning/40",
  "2": "data-[state=on]:border-2 data-[state=on]:border-status-info data-[state=on]:data-[state=on]:text-status-info data-[state=on]:ring-2 data-[state=on]:ring-status-info/40",
  "3": "data-[state=on]:border-2 data-[state=on]:border-status-success data-[state=on]:data-[state=on]:text-status-success data-[state=on]:ring-2 data-[state=on]:ring-status-success/40",
  // 清除没有对应的类型色，改用中性反差凑出同等分量的选中感
  [CLEAR_BRUSH]:
    "data-[state=on]:border-2 data-[state=on]:border-foreground data-[state=on]:data-[state=on]:text-foreground data-[state=on]:ring-2 data-[state=on]:ring-foreground/40",
};

// 显式声明透明背景，tailwind-merge 才有同类可比，能压掉原语选中态自带的 bg-accent 灰底
const BRUSH_ON_BASE = "data-[state=on]:bg-transparent data-[state=on]:font-medium";

/** ISO 日期串按字典序比较即等价于按时间先后比较 */
const inSpan = (date: string, a: string, b: string) =>
  a <= b ? date >= a && date <= b : date >= b && date <= a;

const isWeekend = (date: string) => dayOfWeek(date) === 0 || dayOfWeek(date) === 6;

function SummaryRow(props: { label: string; children: ReactNode }) {
  return (
    <div className="flex items-baseline justify-between gap-3">
      <dt className="text-muted-foreground">{props.label}</dt>
      <dd className="text-right">{props.children}</dd>
    </div>
  );
}

function Panel(props: { title?: string; className?: string; children: ReactNode }) {
  return (
    <div className={cn("space-y-3 rounded-xl border border-border p-4", props.className)}>
      {props.title === undefined ? null : (
        <h2 className="text-sm font-semibold">{props.title}</h2>
      )}
      {props.children}
    </div>
  );
}

function MonthPanel(props: {
  year: number;
  month0: number;
  renderDay: (date: string) => ReactNode;
  onLeave: () => void;
}) {
  const [from, to] = monthBounds(props.year, props.month0);
  return (
    <div className="space-y-2">
      <div className="text-sm font-medium tabular-nums">{from.slice(0, 7)}</div>
      <CalendarGrid
        weekdayKeys={CALENDAR_WEEKDAY_KEYS}
        from={from}
        to={to}
        renderDay={props.renderDay}
        onLeave={props.onLeave}
      />
    </div>
  );
}

/**
 * 条目走 `PUT {id}/entries` 整体替换，故本页在本地攒完整张日历再一次性提交，
 * 中途不发请求；未保存就离开会丢掉全部修改，所以脏状态下要拦一道确认。
 */
export function HolidayCalendarEditor(props: {
  calendar: JcStackAttendancePolicyHolidayCalendarDto;
}) {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const calendar = props.calendar;
  const timeZone = useTenantTimeZone();
  const today = todayIso(timeZone);
  const year = calendar.year ?? Number(today.slice(0, 4));

  const [entries, setEntries] = useState<EntryMap>(() => toEntryMap(calendar.entries));
  const [exclusions, setExclusions] = useState<ExclusionSet>(() =>
    toExclusionSet(calendar.exclusions),
  );
  const [month, setMonth] = useState(() => initialMonth(year, today));
  const [brush, setBrush] = useState<number | null>(0);
  const [rangeStart, setRangeStart] = useState<string | null>(null);
  const [hoverDate, setHoverDate] = useState<string | null>(null);
  const [dirty, setDirty] = useState(false);

  // 画笔与删除按钮按权限隐藏，但格子仍要能悬停看提示，所以点选是单独判权限置空而不是整块隐藏
  const canUpdate = usePermission(AttendancePermissions.HolidayCalendars.Update);

  // 保存成功后的那次跳转不该再被脏检查拦。用 ref 而不是 state：撤防必须在同一个事件里立即生效，
  // 走 state 就得再套一层 flushSync 才能赶在 navigate 之前渲染出去。
  const leaving = useRef(false);

  // useBlocker 把这两个回调放进 effect 依赖，内联箭头会让 history.block 每渲染重订阅一次
  const shouldBlockFn = useCallback(() => dirty && !leaving.current, [dirty]);

  const blocker = useBlocker({
    shouldBlockFn,
    // 默认值是 true，干净的页面按 F5 或关标签页也会弹浏览器原生确认
    enableBeforeUnload: shouldBlockFn,
    withResolver: true,
  });

  const impact = useConfirmImpact();

  // 改到已核算的日子时先让 HR 看影响面：确认即保存并重算，取消即不保存
  const replace = usePutApiAttendanceHolidayCalendarsIdEntries({
    mutation: {
      mutationFn: async ({ id, data }) => {
        const preview = await postApiAttendanceHolidayCalendarsIdEntriesPreview(id, data);
        if (isImpactEmpty(preview)) return putApiAttendanceHolidayCalendarsIdEntries(id, data);
        if (!(await impact.confirm(preview, L("App::ConfigImpactTitle")))) throw new SubmitCancelledError();
        const saved = await putApiAttendanceHolidayCalendarsIdEntries(id, {
          ...data,
          recalculateAfterSave: true,
        });
        if (saved.recalculationSkipped?.length)
          toast.warning(L("App::ConfigImpactSkipped"), {
            description: saved.recalculationSkipped.map((p) => p.periodCode).join("、"),
          });
        return saved;
      },
      onSuccess: () => {
        leaving.current = true;
        toast.success(L("App::HolidayCalendar:Saved"));
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceHolidayCalendarsQueryKey(),
        });
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceHolidayCalendarsIdQueryKey(calendar.id),
        });
        void invalidateNextYearStatus(queryClient);
        // 跳转被拒（路由报错）时页面还停在原地，撤掉的防线要装回去
        navigate({ to: "/holiday-calendars" }).catch(() => {
          leaving.current = false;
        });
      },
      // ReplaceEntries 是原子操作，一条越界会让整批被拒；把后端定位到具体日期的消息透出
      onError: (error) => {
        if (error instanceof SubmitCancelledError) return;
        showBackendError(error);
      },
    },
  });

  // Esc 撤掉待选段：页面没有对话框那层 onEscapeKeyDown 可用，只能自己听
  useEffect(() => {
    if (rangeStart === null) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") setRangeStart(null);
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [rangeStart]);

  const pick = (date: string) => {
    const result = applyRange(entries, exclusions, rangeStart ?? date, date, brush, "");
    setEntries(result.map);
    setExclusions(result.exclusions);
    setRangeStart(rangeStart === null ? date : null);
    setDirty(true);
  };

  // 取数在后端按需进行并落库缓存；这里只读结果，不直接访问外部数据源
  const statutory = useGetApiAttendanceStatutoryHolidaysYear(year, {
    query: { enabled: false, staleTime: Number.POSITIVE_INFINITY },
  });

  const [plan, setPlan] = useState<PrefillItem[] | null>(null);
  const [overwriteManual, setOverwriteManual] = useState(false);

  const prefill = async (overwrite: boolean) => {
    const { data, isError } = await statutory.refetch();
    // 四种结果分开说。最容易混的是「取到了但公告没发」与「已经全部预填过」——
    // 两者都是补入 0 条，而前者该去等公告，后者不用再管
    if (isError || !data) {
      toast.error(L("App::HolidayCalendar:PrefillFailed"));
      return;
    }
    if (data.feedConfigured === false) {
      toast.warning(L("App::HolidayCalendar:PrefillNoFeed"));
      return;
    }
    if (data.published !== true) {
      toast.info(L("App::HolidayCalendar:PrefillUnpublished", String(year)));
      return;
    }
    const next = planPrefill(entries, exclusions, year, data.entries, overwrite);
    if (next.length === 0) {
      toast.info(L("App::HolidayCalendar:PrefillNone"));
      return;
    }
    setPlan(next);
  };

  // 确认弹窗的产出：选中的写成预填条目，**取消的记成排除**。取消这个动作就是在说
  // 「这天业务上不是节假日」，记下来下次才不会再问同一天
  const confirmPrefill = (accepted: ReadonlySet<string>) => {
    if (plan === null) return;
    const result = applyPrefill(entries, exclusions, plan, accepted);
    setEntries(result.map);
    setExclusions(result.exclusions);
    setDirty(true);
    setPlan(null);
    toast.success(L("App::HolidayCalendar:PrefillDone", String(accepted.size)));
  };

  const save = () => {
    if (!calendar.id) return;
    const payload: JcStackAttendancePolicyHolidayEntryDto[] = toEntryList(entries).map((entry) => ({
      date: entry.date,
      type: entry.type as JcStackAttendancePolicyHolidayEntryType,
      description: entry.description.trim() || undefined,
      source: entry.source as JcStackAttendancePolicyHolidayEntryDto["source"],
    }));
    replace.mutate({
      id: calendar.id,
      data: { entries: payload, exclusions: [...exclusions].sort() },
    });
  };

  const renderDay = (date: string) => {
    const entry = entries.get(date);
    const excluded = entry === undefined && exclusions.has(date);
    const typeLabel =
      entry !== undefined
        ? L(HOLIDAY_ENTRY_TYPE_KEYS[entry.type])
        : excluded
          ? L("App::HolidayCalendar:Excluded")
          : "";
    // 没有标记的日子与个人日历的「未核算」同款：虚线边框、无底色；周末只多一层淡底作提示
    const unmarkedFill = cn(
      excluded ? EXCLUDED_FILL : UNMARKED_FILL,
      isWeekend(date) && WEEKEND_FILL,
    );
    const fill = entry === undefined ? unmarkedFill : ENTRY_TYPE_FILL[entry.type];
    const pending = rangeStart === date;
    const previewing =
      rangeStart !== null && hoverDate !== null && inSpan(date, rangeStart, hoverDate);
    return (
      <DayCell
        date={date}
        ariaLabel={typeLabel === "" ? date : `${date} ${typeLabel}`}
        // 排除日也要把字写在格子上：只剩一圈实线边框时，容易被读成「这天上班」；完整说法放悬停提示
        label={
          entry !== undefined
            ? entry.description || typeLabel
            : excluded
              ? L("App::HolidayCalendar:ExcludedShort")
              : undefined
        }
        fill={fill}
        dotClassName={entry === undefined ? undefined : ENTRY_TYPE_FILL[entry.type]}
        className={cn(previewing && "border-primary/60 hover:border-primary/60")}
        onClick={canUpdate ? () => pick(date) : undefined}
        // 只有待选段时才记录悬停，免得平时每划过一格就重渲染整页
        onHover={rangeStart === null ? undefined : () => setHoverDate(date)}
        tooltip={
          entry === undefined
            ? excluded
              ? () => (
                  <div className="space-y-1">
                    <div className="tabular-nums">{date}</div>
                    <div>{typeLabel}</div>
                  </div>
                )
              : undefined
            : () => (
                <div className="space-y-1">
                  <div className="tabular-nums">{date}</div>
                  <div>{typeLabel}</div>
                  {entry.description === "" ? null : (
                    <div className="text-muted-foreground">{entry.description}</div>
                  )}
                </div>
              )
        }
        overlay={
          // 待选起点画在格子内侧，与键盘焦点的外圈分处两层，两者同时出现也不会混作一个
          pending ? (
            <>
              <span className="pointer-events-none absolute inset-0 rounded-md border-2 border-primary" />
              <span className="pointer-events-none absolute top-1 right-1 size-1.5 rounded-full bg-primary" />
            </>
          ) : undefined
        }
      />
    );
  };

  const clearHover = () => setHoverDate(null);

  const list = toEntryList(entries);

  return (
    <>
      <div className="@container/body">
        <div className="grid gap-4 @4xl/body:grid-cols-[minmax(0,1fr)_20rem]">
          <div className="@container/calendars space-y-3 rounded-xl border border-border bg-card p-4">
            <div className="flex flex-wrap items-center gap-1">
              <Button
                type="button"
                variant="ghost"
                size="icon"
                aria-label={L("App::HolidayCalendar:PrevMonth")}
                disabled={month === 0}
                onClick={() => setMonth((current) => Math.max(0, current - 1))}
              >
                <ChevronLeft className="size-4" />
              </Button>
              <Button
                type="button"
                variant="ghost"
                size="icon"
                aria-label={L("App::HolidayCalendar:NextMonth")}
                disabled={month === 11}
                onClick={() => setMonth((current) => Math.min(11, current + 1))}
              >
                <ChevronRight className="size-4" />
              </Button>
              {MONTHS.map((value) => (
                <Button
                  key={value}
                  type="button"
                  variant="ghost"
                  size="sm"
                  aria-label={L("App::MonthOfYear", String(value + 1))}
                  aria-current={value === month}
                  className={cn(
                    "tabular-nums",
                    value === month && "bg-accent text-accent-foreground",
                  )}
                  onClick={() => setMonth(value)}
                >
                  {value + 1}
                </Button>
              ))}
              {rangeStart !== null && (
                <span className="text-xs text-primary">
                  {L("App::HolidayCalendar:RangePending", rangeStart)}
                </span>
              )}
            </div>

            {/* 与个人月报日历同一形态：一次只看一个月，宽屏也不并排第二个月 */}
            <MonthPanel year={year} month0={month} renderDay={renderDay} onLeave={clearHover} />

            <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground">
              {ENTRY_TYPES.map((type) => (
                <span key={type} className="flex items-center gap-1.5">
                  <CalendarSwatch className={ENTRY_TYPE_FILL[type]} />
                  {L(HOLIDAY_ENTRY_TYPE_KEYS[type])}
                </span>
              ))}
              <span className="flex items-center gap-1.5">
                <CalendarSwatch className={WEEKEND_FILL} />
                {L("App::HolidayCalendar:Weekend")}
              </span>
              <span className="flex items-center gap-1.5">
                <CalendarSwatch className={EXCLUDED_FILL} />
                {L("App::HolidayCalendar:Excluded")}
              </span>
            </div>
          </div>

          <aside className="space-y-4">
            <PermissionGuard policy={AttendancePermissions.HolidayCalendars.Update}>
              <Panel title={L("App::HolidayCalendar:Brush")}>
                <ToggleGroup
                  type="single"
                  variant="outline"
                  spacing={1}
                  className="flex-wrap"
                  aria-label={L("App::HolidayCalendar:Brush")}
                  value={brush === null ? CLEAR_BRUSH : String(brush)}
                  onValueChange={(value) => {
                    if (!value) return;
                    setBrush(value === CLEAR_BRUSH ? null : Number(value));
                  }}
                >
                  {ENTRY_TYPES.map((type) => (
                    <ToggleGroupItem
                      key={type}
                      value={String(type)}
                      className={cn(BRUSH_ON_BASE, BRUSH_ON_CLASSES[type])}
                    >
                      {L(HOLIDAY_ENTRY_TYPE_KEYS[type])}
                    </ToggleGroupItem>
                  ))}
                  <ToggleGroupItem
                    value={CLEAR_BRUSH}
                    className={cn(BRUSH_ON_BASE, BRUSH_ON_CLASSES[CLEAR_BRUSH])}
                  >
                    {L("App::HolidayCalendar:Brush:Clear")}
                  </ToggleGroupItem>
                </ToggleGroup>

                <p className="text-xs text-muted-foreground">
                  {L("App::HolidayCalendar:RangeHint")}
                </p>

                {/* 按钮不再按年份出现与否：年份有没有安排，要问过数据源才知道，
                    而「按钮不见了」说不清是没安排还是没权限 */}
                <div className="space-y-2">
                  <Button
                    type="button"
                    variant="outline"
                    disabled={statutory.isFetching}
                    onClick={() => void prefill(overwriteManual)}
                  >
                    <Wand2 className="size-3.5" />
                    {L("App::HolidayCalendar:Prefill")}
                  </Button>
                  <p className="text-xs text-muted-foreground">
                    {L("App::HolidayCalendar:PrefillHint")}
                  </p>
                  {/* 开关必须在按钮旁边，不能放进确认弹窗：全都被排除或人工调过时计划为空、
                      弹窗不开，放在里面就永远够不着 */}
                  <div className="flex items-center gap-2 pt-1">
                    <Switch
                      id="prefill-overwrite"
                      checked={overwriteManual}
                      onCheckedChange={setOverwriteManual}
                    />
                    <Label htmlFor="prefill-overwrite" className="text-xs font-normal">
                      {L("App::HolidayCalendar:PrefillOverwriteManual")}
                    </Label>
                  </div>
                  <p className="text-xs text-muted-foreground">
                    {L("App::HolidayCalendar:PrefillOverwriteHint")}
                  </p>
                </div>
              </Panel>
            </PermissionGuard>

            <Panel title={L("App::HolidayCalendar:Summary")}>
              <dl className="space-y-1.5 text-sm">
                <SummaryRow label={L("App::CalendarYear")}>
                  <span className="tabular-nums">{year}</span>
                </SummaryRow>
                <SummaryRow label={L("App::HolidayCalendar:Source")}>
                  {L(
                    "App::HolidayCalendar:SourceAilcc",
                  )}
                </SummaryRow>
                <SummaryRow label={L("App::HolidayCalendar:EntryCount")}>
                  <span className="tabular-nums">{list.length}</span>
                </SummaryRow>
                <SummaryRow label={L("App::HolidayCalendar:IsDefault")}>
                  {L(calendar.isDefault === true ? "App::Yes" : "App::No")}
                </SummaryRow>
              </dl>
            </Panel>

            <Panel title={L("App::HolidayCalendar:Entries")}>
              {/* 一整年约 40 条，限高滚动才不会把右栏越撑越高 */}
              <div className="max-h-72 space-y-1 overflow-y-auto">
                {list.map((entry) => (
                  <div key={entry.date} className="flex items-center gap-2 border-b py-1.5 text-sm">
                    <span className="tabular-nums">{entry.date.slice(5)}</span>
                    <StatusBadge status={TYPE_STATUS[entry.type]} className="px-1.5 py-0 text-xs">
                      {L(HOLIDAY_ENTRY_TYPE_KEYS[entry.type])}
                    </StatusBadge>
                    <span className="flex-1 truncate text-muted-foreground">
                      {entry.description}
                    </span>
                    <PermissionGuard policy={AttendancePermissions.HolidayCalendars.Update}>
                      <Button
                        type="button"
                        variant="ghost"
                        size="icon"
                        aria-label={L("Crud:Delete")}
                        onClick={() => {
                          // 走同一条路径：删掉一条已有条目就是在说「这天不是节假日」，记成排除
                          const result = applyRange(
                            entries,
                            exclusions,
                            entry.date,
                            entry.date,
                            null,
                            "",
                          );
                          setEntries(result.map);
                          setExclusions(result.exclusions);
                          setDirty(true);
                        }}
                      >
                        <Trash2 className="size-4" />
                      </Button>
                    </PermissionGuard>
                  </div>
                ))}
              </div>
            </Panel>

            <div className="flex justify-end gap-2">
              <Button
                type="button"
                variant="ghost"
                onClick={() => void navigate({ to: "/holiday-calendars" })}
              >
                {L("Form:Cancel")}
              </Button>
              <PermissionGuard policy={AttendancePermissions.HolidayCalendars.Update}>
                <Button type="button" onClick={save} disabled={replace.isPending}>
                  {L("Form:Save")}
                </Button>
              </PermissionGuard>
            </div>
          </aside>
        </div>
      </div>

      <AlertDialog
        open={blocker.status === "blocked"}
        // Esc 与点遮罩在 Radix 里都只是 onOpenChange(false)，不接就等于关掉对话框却把拦截挂在那儿；
        // 与抽屉的离开确认一致，取「继续编辑」而不是「放弃」
        onOpenChange={(open) => {
          if (!open) blocker.reset?.();
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("Form:DiscardTitle")}</AlertDialogTitle>
            <AlertDialogDescription>{L("Form:DiscardBody")}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel onClick={() => blocker.reset?.()}>
              {L("Form:KeepEditing")}
            </AlertDialogCancel>
            <AlertDialogAction onClick={() => blocker.proceed?.()}>
              {L("Form:Discard")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <PrefillDialog
        plan={plan}
        year={year}
        onConfirm={confirmPrefill}
        onCancel={() => setPlan(null)}
      />

      {impact.dialog}
    </>
  );
}
