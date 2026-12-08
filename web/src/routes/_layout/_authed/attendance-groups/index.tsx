import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import { type ReactNode, useCallback, useContext, useMemo } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { Plus, Power, PowerOff, Trash2, TriangleAlert } from "lucide-react";
import { toast } from "sonner";
import {
  deleteApiAttendanceAttendanceGroupsIdVersion,
  getApiAttendanceAttendanceGroupsIdVersion,
  getGetApiAttendanceAttendanceGroupsQueryKey,
  postApiAttendanceAttendanceGroupsIdUpdatePreview,
  putApiAttendanceAttendanceGroupsId,
  useDeleteApiAttendanceAttendanceGroupsId,
  useGetApiAttendanceAttendanceGroups,
  usePostApiAttendanceAttendanceGroups,
  usePostApiAttendanceAttendanceGroupsIdActivate,
  usePostApiAttendanceAttendanceGroupsIdDeactivate,
  usePutApiAttendanceAttendanceGroupsId,
} from "@/api/endpoints/attendance-group/attendance-group";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";
import type {
  JcStackAttendancePolicyAttendanceGroupDto,
  JcStackAttendancePolicyCreateUpdateAttendanceGroupDto,
  JcStackAttendancePolicyOvertimeRuleDto,
  JcStackAttendancePolicyShiftMatchDto,
  JcStackAttendancePolicyWorkPatternDto,
  SystemDayOfWeek,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { SubmitCancelledError } from "@/components/abp/crud/abp-form-errors";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { ConfirmImpactContext, isImpactEmpty, useConfirmImpact } from "@/components/attendance/config-impact-dialog";
import { effectiveFromOf, hasUnsavedRuleEdits, undatedVersionOf, versionFormValues } from "@/components/attendance/policy-version";
import {
  PolicyVersionsCard,
  usePolicyVersionActions,
  VersionCountHint,
} from "@/components/attendance/policy-versions";
import { useHolidayCalendarOptions, useShiftOptions } from "@/components/attendance/lookups";
import { SETTLEMENT_MODE_KEYS } from "@/components/attendance/settlement-mode";
import { SettlementModeCell } from "@/components/attendance/settlement-mode-cell";
import { toDateInput, toDateOnly, toDayTimeInput, toDayTimeSpan } from "@/components/attendance/time";
import { FieldHint, FieldLayout } from "@/components/form/field-layout";
import { FormCard } from "@/components/form/form-card";
import { RuleRow } from "@/components/form/rule-row";
import { Button } from "@/components/ui/button";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Switch } from "@/components/ui/switch";
import { Field, FieldDescription, FieldError, FieldLabel } from "@/components/ui/field";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { enumOptions, ROUNDING_MODE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import {
  type AttendanceGroupFormValues,
  createAttendanceGroupSchema,
  emptyOvertimeRules,
  isOvertimeRoundingLegacy,
  OVERTIME_ROUNDING_CHOICES,
  overtimeRoundingFromMinutes,
  overtimeRoundingToMinutes,
  emptyShiftMatchCandidate,
  formatClock,
  type MatchShiftInfo,
  misroutedSegmentStarts,
  EMPTY_VALUES,
  MAX_ROTATION_WEEKS,
  OVERTIME_CATEGORY_KEYS,
  OVERTIME_COMPENSATION_KEYS,
  type OvertimeRuleValue,
  overtimeRulesConfigured,
  restDaysLabel,
  type ShiftMatchCandidateValue,
  type ShiftMatchValue,
  shiftMatchAllowed,
  timeSpanMinutes,
  uncoveredRanges,
  WEEKDAYS_UI,
  WORK_PATTERN_TYPE_KEYS,
  workPatternVisibility,
} from "@/routes/_layout/_authed/attendance-groups/-group-form";
import { GroupOverview } from "@/routes/_layout/_authed/attendance-groups/-group-overview-view";
import { PatternPreview } from "@/routes/_layout/_authed/attendance-groups/-pattern-preview";

function WorkPatternTypeCell(props: { value: number | undefined }) {
  const L = useLocalization();
  const key = WORK_PATTERN_TYPE_KEYS[props.value ?? 0];
  return <>{key ? L(key) : props.value}</>;
}

function IsActiveCell(props: { active: boolean | undefined }) {
  const L = useLocalization();
  return (
    <StatusBadge status={props.active ? "success" : "neutral"}>
      {L(props.active ? "App::Active" : "App::Inactive")}
    </StatusBadge>
  );
}

const col = createAbpColumns<JcStackAttendancePolicyAttendanceGroupDto>();
const columns = [
  col.text("code", "App::GroupCode"),
  col.text("name", "App::GroupName", {
    cell: ({ row }) => (
      <>
        {row.original.name}
        <VersionCountHint count={row.original.versions?.length} />
      </>
    ),
  }),
  col.display({
    id: "workPatternType",
    header: columnHeader("App::WorkPatternType"),
    cell: ({ row }) => <WorkPatternTypeCell value={row.original.workPattern?.type} />,
    enableSorting: false,
  }),
  col.display({
    id: "settlementMode",
    header: columnHeader("App::SettlementMode"),
    cell: ({ row }) => <SettlementModeCell value={row.original.settlementMode} />,
    enableSorting: false,
  }),
  col.display({
    id: "isActive",
    header: columnHeader("App::IsActive"),
    cell: ({ row }) => <IsActiveCell active={row.original.isActive} />,
    enableSorting: false,
  }),
];

export const Route = createFileRoute("/_layout/_authed/attendance-groups/")({
  beforeLoad: requirePermission(AttendancePermissions.AttendanceGroups.Default),
  component: AttendanceGroupsRoute,
});

/**
 * 保存前先问一句：这次改动会改写多少条已核算的结果。确认之后才带上重算标志提交。
 * 空影响面那条路不带 `recalculateAfterSave`——没有要重算的东西。
 */
function useUpdateAttendanceGroup(
  options?: Parameters<typeof usePutApiAttendanceAttendanceGroupsId>[0],
) {
  const L = useLocalization();
  const confirm = useContext(ConfirmImpactContext);
  return usePutApiAttendanceAttendanceGroupsId({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ id, data }) => {
        const impact = await postApiAttendanceAttendanceGroupsIdUpdatePreview(id, data);
        if (isImpactEmpty(impact)) return putApiAttendanceAttendanceGroupsId(id, data);
        if (!(await confirm(impact, L("App::ConfigImpactTitle")))) throw new SubmitCancelledError();
        const saved = await putApiAttendanceAttendanceGroupsId(id, {
          ...data,
          recalculateAfterSave: true,
        });
        if (saved.recalculationSkipped?.length)
          toast.warning(L("App::ConfigImpactSkipped"), {
            description: saved.recalculationSkipped.map((p) => p.periodCode).join("、"),
          });
        return saved;
      },
    },
  });
}

const attendanceGroupService = createCrudService({
  useList: useGetApiAttendanceAttendanceGroups,
  useCreate: usePostApiAttendanceAttendanceGroups,
  useUpdate: useUpdateAttendanceGroup,
  useDelete: useDeleteApiAttendanceAttendanceGroupsId,
  listKey: getGetApiAttendanceAttendanceGroupsQueryKey,
  policy: AttendancePermissions.AttendanceGroups.Default,
  supportsFilter: true,
});

function AttendanceGroupsRoute() {
  const impact = useConfirmImpact();
  return (
    <ConfirmImpactContext.Provider value={impact.confirm}>
      <AttendanceGroupsPage />
      {impact.dialog}
    </ConfirmImpactContext.Provider>
  );
}

/** 按 category 匹配而非数组下标：后端固定三条但不保证返回顺序与表单固定行一致。 */
function normalizeOvertimeRules(
  rules: JcStackAttendancePolicyOvertimeRuleDto[] | null | undefined,
): OvertimeRuleValue[] {
  return emptyOvertimeRules().map((blank) => {
    const match = rules?.find((rule) => String(rule.category ?? 0) === blank.category);
    if (!match) return blank;
    return {
      category: blank.category,
      compensation: match.compensation == null ? "" : String(match.compensation),
      multiplier: match.multiplier ?? Number.NaN,
      roundingMinutes: overtimeRoundingFromMinutes(match.roundingMinutes),
      roundingMode: match.roundingMode == null ? "" : String(match.roundingMode),
      dailyCapMinutes: match.dailyCapMinutes ?? Number.NaN,
      minimumMinutes: match.minimumMinutes ?? Number.NaN,
      roundingToleranceMinutes: match.roundingToleranceMinutes ?? Number.NaN,
    };
  });
}

function toShiftMatchValue(
  dto: JcStackAttendancePolicyShiftMatchDto | null | undefined,
): ShiftMatchValue {
  const candidates = (dto?.candidates ?? []).map((candidate) => {
    const start = toDayTimeInput(candidate.windowStart);
    const end = toDayTimeInput(candidate.windowEnd);
    return {
      shiftId: candidate.shiftId ?? "",
      start: start.time,
      startNextDay: start.nextDay,
      end: end.time,
      endNextDay: end.nextDay,
    };
  });
  return { enabled: candidates.length > 0, candidates };
}

/** 开关关着、或排班模式不支持时不发：后端收到空的 shiftMatch 即不按打卡匹配。 */
function toShiftMatchDto(
  value: AttendanceGroupFormValues,
): JcStackAttendancePolicyShiftMatchDto | undefined {
  if (!value.shiftMatch.enabled || !shiftMatchAllowed(value.workPattern.type)) return undefined;
  return {
    candidates: value.shiftMatch.candidates.map((candidate) => ({
      shiftId: candidate.shiftId,
      windowStart: toDayTimeSpan(candidate.start, candidate.startNextDay),
      windowEnd: toDayTimeSpan(candidate.end, candidate.endNextDay),
    })),
  };
}

function toValues(record: JcStackAttendancePolicyAttendanceGroupDto): AttendanceGroupFormValues {
  const pattern = record.workPattern;
  return {
    code: record.code ?? "",
    name: record.name ?? "",
    workPattern: {
      type: String(pattern?.type ?? 0),
      shiftId: pattern?.shiftId ?? "",
      restDays: pattern?.restDays ?? [],
      altRestDays: pattern?.altRestDays ?? [],
      sequence: (pattern?.sequence ?? []).map((id) => id ?? ""),
      anchorDate: toDateInput(pattern?.anchorDate),
      rotationWeeks: pattern?.rotationWeeks ?? Number.NaN,
    },
    holidayCalendarCode: record.holidayCalendarCode ?? "",
    monthlyOvertimeCapMinutes: record.monthlyOvertimeCapMinutes ?? Number.NaN,
    makeupDeadlineHours: record.makeupDeadlineHours ?? Number.NaN,
    generateIssues: record.generateIssues ?? true,
    lateAbsenceGraceMinutes: record.lateAbsenceGraceMinutes ?? Number.NaN,
    lateAbsenceStepMinutes: record.lateAbsenceStepMinutes ?? Number.NaN,
    earlyLeaveAbsenceGraceMinutes: record.earlyLeaveAbsenceGraceMinutes ?? Number.NaN,
    earlyLeaveAbsenceStepMinutes: record.earlyLeaveAbsenceStepMinutes ?? Number.NaN,
    overtimeEnabled: record.overtimeEnabled ?? false,
    overtimeRules: normalizeOvertimeRules(record.overtimeRules),
    settlementMode: String(record.settlementMode ?? 0),
    shiftMatch: toShiftMatchValue(record.shiftMatch),
    ...versionFormValues(record),
  };
}

/** 表单只把星期存成数字，生成侧却是 0…6 的字面量联合，故在出口处收窄一次。 */
const toDayOfWeeks = (days: number[]) => days as SystemDayOfWeek[];

/**
 * 按类型清空不适用的排班字段：交替周或周期带着上次切换类型时填的休息日/序列提交，
 * 后端的 WorkPattern 只认当前类型对应的字段，其余原样忽略也不必发。
 * restDays 两侧都是 .NET DayOfWeek 值，直接透传，不做重排。
 */
function toInput(
  value: AttendanceGroupFormValues,
): JcStackAttendancePolicyCreateUpdateAttendanceGroupDto {
  const visibility = workPatternVisibility(value.workPattern.type);
  const workPattern: JcStackAttendancePolicyWorkPatternDto = {
    type: Number(value.workPattern.type) as JcStackAttendancePolicyWorkPatternDto["type"],
    shiftId: visibility.shift ? value.workPattern.shiftId || undefined : undefined,
    restDays: visibility.restDays ? toDayOfWeeks(value.workPattern.restDays) : undefined,
    altRestDays: visibility.altRestDays ? toDayOfWeeks(value.workPattern.altRestDays) : undefined,
    sequence: visibility.sequence
      ? value.workPattern.sequence.map((id) => id || null)
      : undefined,
    anchorDate: visibility.anchor ? toDateOnly(value.workPattern.anchorDate) : undefined,
    rotationWeeks:
      visibility.rotationWeeks && !Number.isNaN(value.workPattern.rotationWeeks)
        ? value.workPattern.rotationWeeks
        : undefined,
  };
  return {
    code: value.code,
    name: value.name,
    workPattern,
    holidayCalendarCode: value.holidayCalendarCode || undefined,
    monthlyOvertimeCapMinutes: Number.isNaN(value.monthlyOvertimeCapMinutes)
      ? undefined
      : value.monthlyOvertimeCapMinutes,
    makeupDeadlineHours: Number.isNaN(value.makeupDeadlineHours)
      ? undefined
      : value.makeupDeadlineHours,
    generateIssues: value.generateIssues,
    lateAbsenceGraceMinutes: Number.isNaN(value.lateAbsenceGraceMinutes)
      ? undefined
      : value.lateAbsenceGraceMinutes,
    lateAbsenceStepMinutes: Number.isNaN(value.lateAbsenceStepMinutes)
      ? undefined
      : value.lateAbsenceStepMinutes,
    earlyLeaveAbsenceGraceMinutes: Number.isNaN(value.earlyLeaveAbsenceGraceMinutes)
      ? undefined
      : value.earlyLeaveAbsenceGraceMinutes,
    earlyLeaveAbsenceStepMinutes: Number.isNaN(value.earlyLeaveAbsenceStepMinutes)
      ? undefined
      : value.earlyLeaveAbsenceStepMinutes,
    overtimeEnabled: value.overtimeEnabled,
    overtimeRules: overtimeRulesConfigured(value.overtimeRules)
      ? value.overtimeRules.map((rule) => ({
          category: Number(rule.category) as JcStackAttendancePolicyOvertimeRuleDto["category"],
          compensation: Number(
            rule.compensation,
          ) as JcStackAttendancePolicyOvertimeRuleDto["compensation"],
          multiplier: rule.multiplier,
          roundingMinutes: overtimeRoundingToMinutes(rule.roundingMinutes),
          roundingMode: (overtimeRoundingToMinutes(rule.roundingMinutes) > 0
            ? Number(rule.roundingMode)
            : null) as JcStackAttendancePolicyOvertimeRuleDto["roundingMode"],
          dailyCapMinutes: Number.isNaN(rule.dailyCapMinutes) ? null : rule.dailyCapMinutes,
          minimumMinutes: Number.isNaN(rule.minimumMinutes) ? null : rule.minimumMinutes,
          roundingToleranceMinutes: Number.isNaN(rule.roundingToleranceMinutes)
            ? null
            : rule.roundingToleranceMinutes,
        }))
      : [],
    settlementMode: Number(
      value.settlementMode,
    ) as JcStackAttendancePolicyCreateUpdateAttendanceGroupDto["settlementMode"],
    shiftMatch: toShiftMatchDto(value),
    effectiveFrom: effectiveFromOf(value),
    undatedVersion: undatedVersionOf(value),
  };
}

/**
 * 宽面板下排班设置按「左标签右控件」排，窄屏回落成上下堆叠。
 * 左列的标签只作视觉呈现，字段组件自带的 label 仍在（`sr-only`），htmlFor 绑定与读屏播报不受影响；
 * 序列这类右侧每个控件各有可见标签的行传 `keepControlLabels`，不做隐藏。
 */
function SettingRow(props: {
  label: string;
  /** 标签下的一行小字，说明这一行留空意味着什么。 */
  hint?: string;
  keepControlLabels?: boolean;
  children: ReactNode;
}) {
  return (
    <div className="grid gap-2 sm:grid-cols-[120px_minmax(0,1fr)] sm:gap-4">
      <div className="space-y-0.5 sm:pt-2">
        <span aria-hidden className="block text-sm font-medium">
          {props.label}
        </span>
        {props.hint && <span className="block text-xs text-muted-foreground">{props.hint}</span>}
      </div>
      <div
        className={cn(
          "min-w-0 space-y-2",
          props.keepControlLabels !== true && "[&_[data-slot=field-label]]:sr-only",
        )}
      >
        {props.children}
      </div>
    </div>
  );
}

/** 亮起的是休息日，一行七个比七个下拉更贴近 HR 看排班的方式。 */
function RestDayToggles(props: {
  name: string;
  label: string;
  hint?: string;
  summary?: string;
  value: number[];
  errors: unknown[];
  onChange: (value: number[]) => void;
}) {
  const L = useLocalization();
  const invalid = props.errors.length > 0;
  return (
    <Field data-invalid={invalid ? true : undefined}>
      <FieldLabel htmlFor={props.name}>{props.label}</FieldLabel>
      {/* 说明在控件之上：控件下方是错误信息的位置，两者挤在一起时出错那一刻会互相顶替。 */}
      {props.summary && <FieldDescription>{props.summary}</FieldDescription>}
      {props.hint && <FieldDescription>{props.hint}</FieldDescription>}
      <ToggleGroup
        id={props.name}
        type="multiple"
        variant="outline"
        size="sm"
        spacing={1}
        value={props.value.map(String)}
        onValueChange={(next) => props.onChange(next.map(Number))}
      >
        {WEEKDAYS_UI.map((day) => (
          <ToggleGroupItem
            key={day.dow}
            value={String(day.dow)}
            className={cn(
              // 与 -pattern-preview.tsx 的休息格同一套语义 token，按下即代表「这天休息」，
              // 不依赖 shadcn 默认的 accent 背景（在白色卡片上过淡，禁用态更看不出）。
              "data-[state=on]:border-foreground/40 data-[state=on]:bg-muted data-[state=on]:text-muted-foreground data-[state=on]:line-through",
            )}
          >
            {L(day.key)}
          </ToggleGroupItem>
        ))}
      </ToggleGroup>
      <FieldError
        errors={props.errors.map((e) =>
          typeof e === "string" ? { message: e } : (e as { message?: string }),
        )}
      />
    </Field>
  );
}

/** 时段之间的空档与「午休后的上班卡会被匹配成别的班次」都只提示、不拦保存。 */
function ShiftMatchHints(props: {
  candidates: ShiftMatchCandidateValue[];
  shiftInfo: ReadonlyMap<string, MatchShiftInfo>;
  shiftNames: Record<string, string>;
}) {
  const L = useLocalization();
  const nextDay = L("App::NextDay");
  const gaps = uncoveredRanges(props.candidates);
  const misrouted = misroutedSegmentStarts(props.candidates, props.shiftInfo);
  if (gaps.length === 0 && misrouted.length === 0) return null;
  return (
    <div className="space-y-1">
      {gaps.length > 0 && (
        <FieldHint>
          {L(
            "App::ShiftMatchGaps",
            gaps
              .map((gap) => `${formatClock(gap.start, nextDay)} ~ ${formatClock(gap.end, nextDay)}`)
              .join(L("App::ListSeparator")),
          )}
          {L("App::ShiftMatchGapHint")}
        </FieldHint>
      )}
      {misrouted.map((item) => (
        <p
          key={`${item.shiftId}-${item.segmentStart}`}
          className="flex items-start gap-1.5 text-sm text-status-warning"
        >
          <TriangleAlert width={14} height={14} className="mt-0.5 shrink-0" />
          {L(
            "App::ShiftMatchLunchWarning",
            props.shiftNames[item.shiftId] ?? item.shiftId,
            formatClock(item.segmentStart, nextDay),
            props.shiftNames[item.otherShiftId] ?? item.otherShiftId,
          )}
        </p>
      ))}
    </div>
  );
}

/** 加班表的行：先定性（补偿、倍率、起步），再定量（取整、上限）。 */
const OVERTIME_ATTRIBUTES = [
  "compensation",
  "multiplier",
  "minimumMinutes",
  "roundingMinutes",
  "roundingMode",
  "roundingToleranceMinutes",
  "dailyCapMinutes",
] as const;

const OVERTIME_ATTRIBUTE_LABELS: Record<(typeof OVERTIME_ATTRIBUTES)[number], string> = {
  compensation: "App::OvertimeCompensation",
  multiplier: "App::OvertimeMultiplier",
  minimumMinutes: "App::OvertimeMinimumMinutes",
  roundingMinutes: "App::OvertimeRoundingPrecision",
  roundingMode: "App::OvertimeRoundingMode",
  roundingToleranceMinutes: "App::OvertimeRoundingToleranceMinutes",
  dailyCapMinutes: "App::OvertimeDailyCapMinutes",
};

function AttendanceGroupsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const queryClient = useQueryClient();
  const shiftOptions = useShiftOptions();
  const shiftSelectOptions = [{ value: "", label: L("App::Rest") }, ...shiftOptions];
  const holidayCalendarOptions = useHolidayCalendarOptions();
  const holidayCalendarSelectOptions = [
    { value: "", label: L("App::HolidayCalendarUseDefault") },
    ...holidayCalendarOptions,
  ];
  const shiftLabels = Object.fromEntries(shiftOptions.map((o) => [o.value, o.label]));
  const shiftNames = Object.fromEntries(
    shiftOptions.map((o) => [o.value, o.short ?? o.label]),
  );
  // 与 useShiftOptions 同一条查询，命中同一份缓存；匹配要看班次类型与各段的上班时刻
  const shiftItems = useGetApiAttendanceShifts({ MaxResultCount: 1000 }).data?.items;
  const matchShiftInfo = useMemo(
    () =>
      new Map<string, MatchShiftInfo>(
        (shiftItems ?? [])
          .filter((shift) => shift.id)
          .map((shift) => [
            shift.id as string,
            {
              id: shift.id as string,
              name: shift.name ?? "",
              segmentStarts: (shift.segments ?? [])
                .map((segment) => timeSpanMinutes(segment.start))
                .filter((minutes): minutes is number => minutes !== null)
                .sort((a, b) => a - b),
            },
          ]),
      ),
    [shiftItems],
  );
  // 自由打卡班按自然日归属打卡，没有班段可匹配，后端也不收
  const freePunchShiftIds = new Set(
    (shiftItems ?? []).filter((shift) => shift.type === 2).map((shift) => shift.id),
  );
  const matchShiftOptions = shiftOptions.filter((option) => !freePunchShiftIds.has(option.value));

  const invalidateList = () =>
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAttendanceGroupsQueryKey() });

  // 启停会被后端业务规则拦住（如停用仍被生效中的分配或部门规则引用的组），理由要透给 HR
  const showBackendError = useBackendErrorToast();
  const activate = usePostApiAttendanceAttendanceGroupsIdActivate({
    mutation: {
      onSuccess: () => {
        toast.success(L("Crud:Saved"));
        void invalidateList();
      },
      onError: showBackendError,
    },
  });
  const deactivate = usePostApiAttendanceAttendanceGroupsIdDeactivate({
    mutation: {
      onSuccess: () => {
        toast.success(L("Crud:Saved"));
        void invalidateList();
      },
      onError: showBackendError,
    },
  });

  const canUpdate = can(AttendancePermissions.AttendanceGroups.Update);

  const sheet = useAbpSheet(attendanceGroupService, {
    emptyValues: EMPTY_VALUES,
    toValues,
    toCreate: toInput,
    toUpdate: toInput,
    schema: () => createAttendanceGroupSchema(L),
    // 新建态给宾语；编辑/查看态以考勤组名称领衔，编码是第二个标识，放副标题。
    title: (mode, record) =>
      mode === "create" ? L("App::AttendanceGroupCreateTitle") : (record?.name ?? ""),
    subtitle: (mode, record) => (mode === "create" ? undefined : (record?.code ?? undefined)),
  });

  const versions = usePolicyVersionActions({
    open: sheet.open,
    close: sheet.close,
    record: sheet.record,
    mode: sheet.mode,
    fetchVersion: getApiAttendanceAttendanceGroupsIdVersion,
    deleteVersion: deleteApiAttendanceAttendanceGroupsIdVersion,
    listKey: getGetApiAttendanceAttendanceGroupsQueryKey,
  });

  // 引用必须稳定：它进 AbpTable 的 columns memo 依赖，内联箭头会让列模型每渲染重建，
  // 开发期的 churn 告警又会被 dev server 回送给客户端，形成越滚越大的告警回路。
  const activateMutate = activate.mutate;
  const deactivateMutate = deactivate.mutate;

  const activationMenuItem = useCallback(
    (record: JcStackAttendancePolicyAttendanceGroupDto) => {
      const id = record.id;
      if (!canUpdate || !id) return undefined;
      return record.isActive ? (
        <DropdownMenuItem key="deactivate" onClick={() => deactivateMutate({ id })}>
          <PowerOff />
          {L("App::Deactivate")}
        </DropdownMenuItem>
      ) : (
        <DropdownMenuItem key="activate" onClick={() => activateMutate({ id })}>
          <Power />
          {L("App::Activate")}
        </DropdownMenuItem>
      );
    },
    // 只依赖稳定引用：mutation 对象每渲染都是新的，放进依赖等于没有 memo；
    // react-query 的 mutate 函数本身跨渲染稳定，用它。
    [canUpdate, deactivateMutate, activateMutate, L],
  );

  const t = useAbpTable(attendanceGroupService, {
    columns,
    query: { defaults: { Filter: "" } },
    onOpen: versions.openFromList,
    row: { menu: activationMenuItem },
  });

  const overtimeRuleCell = (index: number, attribute: (typeof OVERTIME_ATTRIBUTES)[number]) => {
    const name = `overtimeRules[${index}].${attribute}` as const;
    const label = `${L(OVERTIME_CATEGORY_KEYS[index])} ${L(OVERTIME_ATTRIBUTE_LABELS[attribute])}`;
    return (
      <sheet.form.AppField name={name}>
        {(field) => {
          switch (attribute) {
            case "compensation":
              return (
                <field.SelectField
                  label={label}
                  options={[
                    { value: "", label: L("App::OvertimeCompensation:NotSet") },
                    ...enumOptions(OVERTIME_COMPENSATION_KEYS, L),
                  ]}
                />
              );
            case "roundingMinutes":
              return (
                <field.SelectField
                  label={label}
                  options={[
                    { value: "", label: L("App::OvertimeCompensation:NotSet") },
                    ...OVERTIME_ROUNDING_CHOICES.map((choice) => ({ value: choice.value, label: L(choice.key) })),
                    ...(isOvertimeRoundingLegacy(field.state.value as string)
                      ? [
                          {
                            value: field.state.value as string,
                            label: L("App::OvertimeRoundingOther", field.state.value as string),
                            disabled: true,
                          },
                        ]
                      : []),
                  ]}
                />
              );
            case "roundingMode":
              return (
                <field.SelectField
                  label={label}
                  options={[
                    { value: "", label: L("App::OvertimeCompensation:NotSet") },
                    ...enumOptions(ROUNDING_MODE_KEYS, L),
                  ]}
                />
              );
            case "multiplier":
              return <field.NumberField label={label} step="0.1" />;
            default:
              return <field.NumberField label={label} />;
          }
        }}
      </sheet.form.AppField>
    );
  };

  // 三类日子并排成三列，逐行对照着填；每格的标签只留给读屏（「工作日 倍率」），可见的是行首与表头
  const overtimeRulesTable = (
    <div className="space-y-2">
      <div className="-mx-4 overflow-x-auto border-y">
        <table className="w-full min-w-[36rem] text-sm [&_[data-slot=field-label]]:sr-only [&_input[type=number]]:text-right [&_input[type=number]]:tabular-nums">
          <thead>
            <tr className="border-b bg-muted/50 text-left text-xs text-muted-foreground">
              <th className="w-32 px-4 py-2 font-normal" />
              {[0, 1, 2].map((index) => (
                <th key={index} className="px-2 py-2 font-medium">
                  {L(OVERTIME_CATEGORY_KEYS[index])}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {OVERTIME_ATTRIBUTES.map((attribute) => (
              <tr key={attribute} className="border-b align-top last:border-b-0">
                <td className="px-4 py-3 text-muted-foreground">{L(OVERTIME_ATTRIBUTE_LABELS[attribute])}</td>
                {[0, 1, 2].map((index) => (
                  <td key={index} className="px-2 py-1.5">
                    {overtimeRuleCell(index, attribute)}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <FieldHint>{L("App::GroupEdit:OvertimeFoot")}</FieldHint>
    </div>
  );

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::AttendanceGroups")}</h1>

      <t.Table>
        <t.QueryForm>
          <t.queryForm.AppField name="Filter">
            {(field) => <field.TextField label={L("App::GroupName")} />}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>

      <sheet.Sheet size="xl">
        <sheet.form.AppForm>
          <sheet.form.FormErrors />
        </sheet.form.AppForm>

        {sheet.mode !== "create" && sheet.mode !== undefined && (
          <sheet.form.Subscribe
            selector={(state) =>
              [state.values.versionMode, state.values.versionFrom, hasUnsavedRuleEdits(state.fieldMeta)] as const
            }
          >
            {([saveMode, loadedFrom, dirty]) => (
              <PolicyVersionsCard
                versions={sheet.record?.versions ?? []}
                loadedFrom={loadedFrom}
                todayFrom={versions.todayFrom}
                readOnly={sheet.readOnly}
                busy={versions.busy}
                dirty={dirty}
                saveMode={saveMode}
                onSaveModeChange={(next) => sheet.form.setFieldValue("versionMode", next)}
                onSelect={versions.select}
                onDelete={versions.remove}
                newDateField={
                  <sheet.form.AppField name="newVersionFrom">
                    {(field) => <field.DateField label={L("App::VersionNewFrom")} required />}
                  </sheet.form.AppField>
                }
              />
            )}
          </sheet.form.Subscribe>
        )}

        {sheet.readOnly ? (
          <sheet.form.Subscribe selector={(state) => state.values}>
            {(values) => (
              <GroupOverview
                values={values}
                shiftNames={shiftNames}
                shiftLabels={shiftLabels}
                holidayCalendarLabel={
                  holidayCalendarOptions.find((option) => option.value === values.holidayCalendarCode)?.label
                }
              />
            )}
          </sheet.form.Subscribe>
        ) : (
          <>
          <FormCard title={L("App::GroupSection:Basics")}>
            <FieldLayout className="grid grid-cols-[repeat(auto-fit,minmax(min(100%,200px),1fr))] gap-3">
              <sheet.form.AppField name="code">
                {(field) => <field.TextField label={L("App::GroupCode")} required />}
              </sheet.form.AppField>
              <sheet.form.AppField name="name">
                {(field) => <field.TextField label={L("App::GroupName")} required />}
              </sheet.form.AppField>
              <sheet.form.AppField name="holidayCalendarCode">
                {(field) => <field.SelectField label={L("App::HolidayCalendarCode")} options={holidayCalendarSelectOptions} />}
              </sheet.form.AppField>
              <sheet.form.AppField name="settlementMode">
                {(field) => (
                  <field.SelectField label={L("App::SettlementMode")} options={enumOptions(SETTLEMENT_MODE_KEYS, L)} />
                )}
              </sheet.form.AppField>
            </FieldLayout>
          </FormCard>

          <FormCard title={L("App::GroupSection:Schedule")}>
            <SettingRow label={L("App::WorkPatternType")}>
              <sheet.form.AppField name="workPattern.type">
                {(field) => (
                    <ToggleGroup
                      type="single"
                      variant="outline"
                      size="sm"
                      spacing={1}
                      aria-label={L("App::WorkPatternType")}
                      value={field.state.value}
                      // 单选不允许落空：Radix 再次点击当前项会回传空串，那会让整段排班输入消失。
                      onValueChange={(next) => {
                        if (next) field.handleChange(next);
                      }}
                    >
                      {enumOptions(WORK_PATTERN_TYPE_KEYS, L).map((option) => (
                        <ToggleGroupItem key={option.value} value={option.value}>
                          {option.label}
                        </ToggleGroupItem>
                      ))}
                    </ToggleGroup>
                )}
              </sheet.form.AppField>
            </SettingRow>

            <sheet.form.Subscribe selector={(state) => state.values.workPattern.type}>
              {(type) => {
                const visibility = workPatternVisibility(type);
                return (
                  <>
                    {visibility.shift && (
                      <SettingRow label={L("App::ShiftForWorkdays")}>
                        <sheet.form.AppField name="workPattern.shiftId">
                          {(field) => (
                            <field.ComboboxField
                              label={L("App::ShiftForWorkdays")}
                              options={shiftOptions}
                              required
                            />
                          )}
                        </sheet.form.AppField>
                      </SettingRow>
                    )}

                    {visibility.restDays && (
                      <SettingRow label={L("App::RestDays")}>
                        <sheet.form.AppField name="workPattern.restDays">
                          {(field) => (
                            <RestDayToggles
                              name={field.name}
                              label={L("App::RestDays")}
                              hint={visibility.altRestDays ? undefined : L("App::RestDaysHint")}
                              summary={
                                visibility.altRestDays
                                  ? restDaysLabel(L, field.state.value)
                                  : undefined
                              }
                              value={field.state.value}
                              errors={field.state.meta.errors}
                              onChange={field.handleChange}
                            />
                          )}
                        </sheet.form.AppField>
                      </SettingRow>
                    )}

                    {visibility.altRestDays && (
                      <SettingRow label={L("App::AltRestDays")}>
                        <sheet.form.AppField name="workPattern.altRestDays">
                          {(field) => (
                            <RestDayToggles
                              name={field.name}
                              label={L("App::AltRestDays")}
                              summary={restDaysLabel(L, field.state.value)}
                              value={field.state.value}
                              errors={field.state.meta.errors}
                              onChange={field.handleChange}
                            />
                          )}
                        </sheet.form.AppField>
                      </SettingRow>
                    )}

                    {visibility.sequence && (
                      <SettingRow
                        label={L(type === "3" ? "App::RotationSequence" : "App::Sequence")}
                        keepControlLabels
                      >
                        <sheet.form.AppField name="workPattern.sequence" mode="array">
                          {(sequenceField) => (
                            <div className="space-y-3">
                              <FieldLayout className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
                                {sequenceField.state.value.map((_: string, index: number) => (
                                  <div
                                    // 序列没有稳定标识，位置就是它的身份：删除靠索引，重排会重编号
                                    key={`sequence-${index}`}
                                    className="flex items-end gap-2"
                                  >
                                    <div className="min-w-0 flex-1">
                                      <sheet.form.AppField name={`workPattern.sequence[${index}]`}>
                                        {(field) => (
                                          <field.SelectField
                                            label={L(
                                              type === "3"
                                                ? "App::RotationSequenceItem"
                                                : "App::SequenceDay",
                                              index + 1,
                                            )}
                                            options={shiftSelectOptions}
                                          />
                                        )}
                                      </sheet.form.AppField>
                                    </div>
                                    <Button
                                      type="button"
                                      variant="ghost"
                                      size="icon"
                                      aria-label={L("App::RemoveSequenceDay")}
                                      onClick={() => sequenceField.removeValue(index)}
                                    >
                                      <Trash2 width={14} height={14} />
                                    </Button>
                                  </div>
                                ))}
                              </FieldLayout>
                              <Button
                                type="button"
                                variant="outline"
                                onClick={() => sequenceField.pushValue("")}
                              >
                                <Plus width={14} height={14} />
                                {L(type === "3" ? "App::AddRotationShift" : "App::AddSequenceDay")}
                              </Button>
                              {type === "3" && (
                                <FieldHint>{L("App::RotationSequenceHint")}</FieldHint>
                              )}
                            </div>
                          )}
                        </sheet.form.AppField>
                      </SettingRow>
                    )}

                    {visibility.rotationWeeks && (
                      <SettingRow label={L("App::RotationWeeks")}>
                        <sheet.form.AppField name="workPattern.rotationWeeks">
                          {(field) => (
                            <field.NumberField
                              label={L("App::RotationWeeks")}
                              description={L("App::RotationWeeksHint", MAX_ROTATION_WEEKS)}
                            />
                          )}
                        </sheet.form.AppField>
                      </SettingRow>
                    )}

                    {visibility.anchor && (
                      <SettingRow
                        label={L(type === "1" || type === "3" ? "App::AnchorMonday" : "App::AnchorDate")}
                      >
                        <sheet.form.AppField name="workPattern.anchorDate">
                          {(field) => (
                            <field.DateField
                              label={L(
                                type === "1" || type === "3" ? "App::AnchorMonday" : "App::AnchorDate",
                              )}
                              description={
                                type === "1"
                                  ? L("App::AnchorMondayHint")
                                  : type === "3"
                                    ? L("App::RotationAnchorHint")
                                    : undefined
                              }
                            />
                          )}
                        </sheet.form.AppField>
                      </SettingRow>
                    )}

                    <SettingRow label={L("App::ShiftMatch")} keepControlLabels>
                      {shiftMatchAllowed(type) ? (
                        <div className="space-y-3">
                          <sheet.form.AppField
                            name="shiftMatch.enabled"
                            listeners={{
                              // 打开时给两行空的候选：至少要两个；时段不预填，由 HR 按班次定
                              onChange: ({ value }) => {
                                if (value && sheet.form.getFieldValue("shiftMatch.candidates").length === 0) {
                                  sheet.form.setFieldValue("shiftMatch.candidates", [
                                    emptyShiftMatchCandidate(),
                                    emptyShiftMatchCandidate(),
                                  ]);
                                }
                              },
                            }}
                          >
                            {(field) => (
                              <field.SwitchField
                                label={L("App::ShiftMatchEnabled")}
                                description={L("App::ShiftMatchEnabledHint")}
                              />
                            )}
                          </sheet.form.AppField>
                          <sheet.form.Subscribe selector={(state) => state.values.shiftMatch.enabled}>
                            {(enabled) =>
                              enabled ? (
                                <sheet.form.AppField name="shiftMatch.candidates" mode="array">
                                  {(candidatesField) => (
                                    <div className="space-y-3">
                                      {candidatesField.state.value.map(
                                        (_: ShiftMatchCandidateValue, index: number) => (
                                          <div
                                            // 候选没有稳定标识，位置就是它的身份：删除靠索引
                                            key={`candidate-${index}`}
                                            className="space-y-2 rounded-md border p-3"
                                          >
                                            <div className="flex items-end gap-2">
                                              <FieldLayout className="grid min-w-0 flex-1 gap-3 sm:grid-cols-3">
                                                <sheet.form.AppField name={`shiftMatch.candidates[${index}].shiftId`}>
                                                  {(field) => (
                                                    <field.ComboboxField
                                                      label={L("App::ShiftMatchCandidateShift")}
                                                      options={matchShiftOptions}
                                                      required
                                                    />
                                                  )}
                                                </sheet.form.AppField>
                                                <sheet.form.AppField name={`shiftMatch.candidates[${index}].start`}>
                                                  {(field) => (
                                                    <field.TimeField label={L("App::ShiftMatchWindowStart")} required />
                                                  )}
                                                </sheet.form.AppField>
                                                <sheet.form.AppField name={`shiftMatch.candidates[${index}].end`}>
                                                  {(field) => (
                                                    <field.TimeField label={L("App::ShiftMatchWindowEnd")} required />
                                                  )}
                                                </sheet.form.AppField>
                                              </FieldLayout>
                                              <Button
                                                type="button"
                                                variant="ghost"
                                                size="icon"
                                                aria-label={L("App::RemoveShiftMatchCandidate")}
                                                onClick={() => candidatesField.removeValue(index)}
                                              >
                                                <Trash2 width={14} height={14} />
                                              </Button>
                                            </div>
                                            <div className="flex flex-wrap gap-x-6">
                                              <sheet.form.AppField name={`shiftMatch.candidates[${index}].startNextDay`}>
                                                {(field) => <field.SwitchField label={L("App::ShiftMatchStartNextDay")} />}
                                              </sheet.form.AppField>
                                              <sheet.form.AppField name={`shiftMatch.candidates[${index}].endNextDay`}>
                                                {(field) => <field.SwitchField label={L("App::ShiftMatchEndNextDay")} />}
                                              </sheet.form.AppField>
                                            </div>
                                          </div>
                                        ),
                                      )}
                                      <FieldError
                                        errors={candidatesField.state.meta.errors.map((e: unknown) =>
                                          typeof e === "string" ? { message: e } : (e as { message?: string }),
                                        )}
                                      />
                                      <Button
                                        type="button"
                                        variant="outline"
                                        onClick={() => candidatesField.pushValue(emptyShiftMatchCandidate())}
                                      >
                                        <Plus width={14} height={14} />
                                        {L("App::AddShiftMatchCandidate")}
                                      </Button>
                                      <ShiftMatchHints
                                        candidates={candidatesField.state.value}
                                        shiftInfo={matchShiftInfo}
                                        shiftNames={shiftNames}
                                      />
                                    </div>
                                  )}
                                </sheet.form.AppField>
                              ) : null
                            }
                          </sheet.form.Subscribe>
                        </div>
                      ) : (
                        <FieldHint>{L("App::ShiftMatchPatternNotSupported")}</FieldHint>
                      )}
                    </SettingRow>
                  </>
                );
              }}
            </sheet.form.Subscribe>
          </FormCard>

          <sheet.form.Subscribe selector={(state) => state.values.workPattern}>
            {(pattern) => (
              <PatternPreview pattern={pattern} shiftNames={shiftNames} shiftLabels={shiftLabels} />
            )}
          </sheet.form.Subscribe>


          <FormCard title={L("App::GroupSection:Thresholds")} description={L("App::GroupEdit:ThresholdsHint")}>
            <div className="-mx-4 -mb-4 divide-y border-t">
              <RuleRow label={L("App::GroupView:LateAbsence")} hint={L("App::GroupEdit:AbsenceHint")}>
                <sheet.form.AppField name="lateAbsenceGraceMinutes">
                  {(field) => (
                    <field.NumberField label={L("App::GroupEdit:AbsenceGrace")} placeholder={L("App::GroupView:AbsenceNone")} />
                  )}
                </sheet.form.AppField>
                <sheet.form.AppField name="lateAbsenceStepMinutes">
                  {(field) => <field.NumberField label={L("App::GroupEdit:AbsenceStep")} placeholder="—" />}
                </sheet.form.AppField>
              </RuleRow>
              <RuleRow label={L("App::GroupView:EarlyAbsence")} hint={L("App::GroupEdit:AbsenceHint")}>
                <sheet.form.AppField name="earlyLeaveAbsenceGraceMinutes">
                  {(field) => (
                    <field.NumberField label={L("App::GroupEdit:AbsenceGrace")} placeholder={L("App::GroupView:AbsenceNone")} />
                  )}
                </sheet.form.AppField>
                <sheet.form.AppField name="earlyLeaveAbsenceStepMinutes">
                  {(field) => <field.NumberField label={L("App::GroupEdit:AbsenceStep")} placeholder="—" />}
                </sheet.form.AppField>
              </RuleRow>
              <RuleRow label={L("App::GroupView:MakeupDeadline")} hint={L("App::GroupEdit:MakeupHint")}>
                <sheet.form.AppField name="makeupDeadlineHours">
                  {(field) => (
                    <field.NumberField label={L("App::GroupEdit:Hours")} placeholder={L("App::GroupView:Unlimited")} />
                  )}
                </sheet.form.AppField>
                <sheet.form.AppField name="generateIssues">
                  {(field) => (
                    <label className="flex items-center gap-2 text-sm sm:mt-6" title={L("App::GroupEdit:IssuesHint")}>
                      <Switch
                        id={field.name}
                        checked={field.state.value}
                        onCheckedChange={(checked: boolean) => field.handleChange(checked)}
                      />
                      {L("App::GenerateIssues")}
                    </label>
                  )}
                </sheet.form.AppField>
              </RuleRow>
            </div>
          </FormCard>

          <FormCard
            title={L("App::GroupView:Overtime")}
            action={
              <sheet.form.AppField name="overtimeEnabled">
                {(field) => (
                  <label className="flex items-center gap-2 text-sm">
                    {L("App::OvertimeEnabled")}
                    <Switch
                      id={field.name}
                      checked={field.state.value}
                      onCheckedChange={(checked: boolean) => field.handleChange(checked)}
                    />
                  </label>
                )}
              </sheet.form.AppField>
            }
          >
            <sheet.form.Subscribe
              selector={(state) =>
                // 关着统计、规则也没填时不摆表格；关着但规则填过的照常显示，免得藏起来的格子拦住保存
                state.values.overtimeEnabled || overtimeRulesConfigured(state.values.overtimeRules)
              }
            >
              {(showRules) =>
                showRules ? (
                  overtimeRulesTable
                ) : (
                  <p className="text-sm text-muted-foreground">{L("App::GroupEdit:OvertimeOffLine")}</p>
                )
              }
            </sheet.form.Subscribe>
          </FormCard>
          </>
        )}
      </sheet.Sheet>
    </section>
  );
}
