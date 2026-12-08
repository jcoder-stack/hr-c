import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import { Plus, Trash2 } from "lucide-react";
import { useContext } from "react";
import { toast } from "sonner";
import {
  deleteApiAttendanceShiftsIdVersion,
  getApiAttendanceShiftsIdVersion,
  getGetApiAttendanceShiftsQueryKey,
  postApiAttendanceShiftsIdUpdatePreview,
  putApiAttendanceShiftsId,
  useDeleteApiAttendanceShiftsId,
  useGetApiAttendanceShifts,
  usePostApiAttendanceShifts,
  usePutApiAttendanceShiftsId,
} from "@/api/endpoints/shift/shift";
import type {
  JcStackAttendancePolicyCreateUpdateShiftDto,
  JcStackAttendancePolicyShiftDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { SubmitCancelledError } from "@/components/abp/crud/abp-form-errors";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { ConfirmImpactContext, isImpactEmpty, useConfirmImpact } from "@/components/attendance/config-impact-dialog";
import {
  EMPTY_VERSION_VALUES,
  effectiveFromOf,
  hasUnsavedRuleEdits,
  undatedVersionOf,
  versionFormValues,
} from "@/components/attendance/policy-version";
import { SHIFT_COLORS, shiftColorClass } from "@/components/attendance/shift-color";
import { PolicyVersionsCard, usePolicyVersionActions, VersionCountHint } from "@/components/attendance/policy-versions";
import { FieldHint, FieldLayout } from "@/components/form/field-layout";
import { FormCard } from "@/components/form/form-card";
import { RuleRow } from "@/components/form/rule-row";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import {
  createShiftSchema,
  REQUIRED_PUNCH_COUNTS,
  shiftFieldVisibility,
  shiftWorkSpan,
  toDayTimeInput,
  toDayTimeSpan,
  toOvertimeStartFields,
  toOvertimeStartSpan,
  toTimeInput,
  toTimeSpan,
  type SegmentValue,
  type ShiftFormValues,
} from "@/routes/_layout/_authed/shifts/-shift-form";
import { shiftTimeline } from "@/routes/_layout/_authed/shifts/-shift-overview";
import { durationText, ShiftOverview } from "@/routes/_layout/_authed/shifts/-shift-overview-view";
import { ShiftTimelineView } from "@/routes/_layout/_authed/shifts/-shift-timeline";

const SHIFT_TYPE_KEYS = {
  0: "App::ShiftType:Fixed",
  1: "App::ShiftType:Flexible",
  2: "App::ShiftType:Free",
};

const TYPE_OPTIONS = [
  { value: "0", labelKey: "App::ShiftType:Fixed" },
  { value: "1", labelKey: "App::ShiftType:Flexible" },
  { value: "2", labelKey: "App::ShiftType:Free" },
];

function ShiftUsageCell(props: { inUse: boolean | undefined }) {
  const L = useLocalization();
  return (
    <StatusBadge status={props.inUse ? "success" : "neutral"}>
      {L(props.inUse ? "App::ShiftUsage:InUse" : "App::ShiftUsage:Unused")}
    </StatusBadge>
  );
}

const col = createAbpColumns<JcStackAttendancePolicyShiftDto>();
const columns = [
  col.text("code", "App::ShiftCode"),
  col.text("name", "App::ShiftName", {
    cell: ({ row }) => (
      <>
        {row.original.name}
        <VersionCountHint count={row.original.versions?.length} />
      </>
    ),
  }),
  col.enum("type", "App::ShiftType", { map: SHIFT_TYPE_KEYS, enableSorting: false }),
  // 数值列右对齐，按设计规范用 tabular-nums 便于纵向扫读；预设里没有整数型，手写 display。
  col.display({
    id: "lateToleranceMinutes",
    header: columnHeader("App::LateToleranceMinutes"),
    cell: ({ row }) => row.original.lateToleranceMinutes,
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.display({
    id: "earlyLeaveToleranceMinutes",
    header: columnHeader("App::EarlyLeaveToleranceMinutes"),
    cell: ({ row }) => row.original.earlyLeaveToleranceMinutes,
    meta: { align: "right", className: "tabular-nums" },
  }),
  // 两数相等即这个班次没扣任何休息，整天班这样配多半漏了午休，列表上一眼就能看出来
  col.display({
    id: "netWorkSpan",
    header: columnHeader("App::ShiftNetWorkSpan"),
    cell: ({ row }) => {
      const work = shiftWorkSpan(row.original);
      return work === null ? "—" : `${work.net} / ${work.span}`;
    },
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.display({
    id: "inUse",
    header: columnHeader("App::ShiftUsage"),
    cell: ({ row }) => <ShiftUsageCell inUse={row.original.inUse} />,
  }),
];

export const Route = createFileRoute("/_layout/_authed/shifts/")({
  beforeLoad: requirePermission(AttendancePermissions.Shifts.Default),
  component: ShiftsRoute,
});

/**
 * 保存前先问一句：这次改动会改写多少条已核算的结果。确认之后才带上重算标志提交。
 * 空影响面那条路不带 `recalculateAfterSave`——没有要重算的东西。
 */
function useUpdateShift(options?: Parameters<typeof usePutApiAttendanceShiftsId>[0]) {
  const L = useLocalization();
  const confirm = useContext(ConfirmImpactContext);
  return usePutApiAttendanceShiftsId({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ id, data }) => {
        const impact = await postApiAttendanceShiftsIdUpdatePreview(id, data);
        if (isImpactEmpty(impact)) return putApiAttendanceShiftsId(id, data);
        if (!(await confirm(impact, L("App::ConfigImpactTitle")))) throw new SubmitCancelledError();
        const saved = await putApiAttendanceShiftsId(id, { ...data, recalculateAfterSave: true });
        if (saved.recalculationSkipped?.length)
          toast.warning(L("App::ConfigImpactSkipped"), {
            description: saved.recalculationSkipped.map((p) => p.periodCode).join("、"),
          });
        return saved;
      },
    },
  });
}

// 端点带 Filter 参数，故 supportsFilter 为 true；写成 false 会让表格直接隐藏搜索框。
const shiftService = createCrudService({
  useList: useGetApiAttendanceShifts,
  useCreate: usePostApiAttendanceShifts,
  useUpdate: useUpdateShift,
  useDelete: useDeleteApiAttendanceShiftsId,
  listKey: getGetApiAttendanceShiftsQueryKey,
  policy: AttendancePermissions.Shifts.Default,
  supportsFilter: true,
});

function ShiftsRoute() {
  const impact = useConfirmImpact();
  return (
    <ConfirmImpactContext.Provider value={impact.confirm}>
      <ShiftsPage />
      {impact.dialog}
    </ConfirmImpactContext.Provider>
  );
}

/** 容忍分钟与打卡次数是判罚口径，新建时留空让 HR 自己定，不替业务方选。 */
const EMPTY_VALUES: ShiftFormValues = {
  code: "",
  name: "",
  type: "0",
  colorIndex: 0,
  lateToleranceMinutes: Number.NaN,
  earlyLeaveToleranceMinutes: Number.NaN,
  requiredPunchCount: "",
  flexInStart: "",
  flexInEnd: "",
  workDurationMinutes: Number.NaN,
  lunchStart: "",
  lunchEnd: "",
  overtimeStartTime: "",
  overtimeStartTimeNextDay: false,
  punchWindowStart: "",
  punchWindowEnd: "",
  punchWindowEndNextDay: false,
  segments: [],
  restBreaks: [],
  ...EMPTY_VERSION_VALUES,
};

function toRequiredPunchCount(count: number | null | undefined): ShiftFormValues["requiredPunchCount"] {
  const value = String(count ?? "");
  return REQUIRED_PUNCH_COUNTS.find((option) => option === value) ?? "";
}

function toSegmentValue(range: { start?: string; end?: string }): SegmentValue {
  const start = toDayTimeInput(range.start);
  const end = toDayTimeInput(range.end);
  return { start: start.time, startNextDay: start.nextDay, end: end.time, endNextDay: end.nextDay };
}

function toValues(record: JcStackAttendancePolicyShiftDto): ShiftFormValues {
  return {
    code: record.code ?? "",
    name: record.name ?? "",
    type: String(record.type ?? 0),
    colorIndex: record.colorIndex ?? 0,
    lateToleranceMinutes: record.lateToleranceMinutes ?? Number.NaN,
    earlyLeaveToleranceMinutes: record.earlyLeaveToleranceMinutes ?? Number.NaN,
    requiredPunchCount: toRequiredPunchCount(record.requiredPunchCount),
    flexInStart: toTimeInput(record.flexInStart),
    flexInEnd: toTimeInput(record.flexInEnd),
    workDurationMinutes: record.workDurationMinutes ?? Number.NaN,
    lunchStart: toTimeInput(record.lunchStart),
    lunchEnd: toTimeInput(record.lunchEnd),
    ...toOvertimeStartFields(record.overtimeStartTime),
    punchWindowStart: toDayTimeInput(record.punchWindowStart).time,
    ...(({ time, nextDay }) => ({ punchWindowEnd: time, punchWindowEndNextDay: nextDay }))(
      toDayTimeInput(record.punchWindowEnd),
    ),
    segments: (record.segments ?? []).map(toSegmentValue),
    restBreaks: (record.restBreaks ?? []).map(toSegmentValue),
    ...versionFormValues(record),
  };
}

/**
 * 按类型清空不适用的字段：自由打卡或弹性班带着上次选固定班时填的段提交，
 * 后端的 Shift 会直接拒绝（ShiftFreeConfigInvalid / ShiftFlexibleConfigInvalid）。
 */
function toInput(value: ShiftFormValues): JcStackAttendancePolicyCreateUpdateShiftDto {
  const visibility = shiftFieldVisibility(value.type);
  return {
    code: value.code,
    name: value.name,
    type: Number(value.type) as JcStackAttendancePolicyCreateUpdateShiftDto["type"],
    colorIndex: value.colorIndex || undefined,
    lateToleranceMinutes: value.lateToleranceMinutes,
    earlyLeaveToleranceMinutes: value.earlyLeaveToleranceMinutes,
    overtimeStartTime: toOvertimeStartSpan(value),
    // 成对提交：只填一头后端会以 Pair 拒绝，这里留给后端报，不在前端悄悄丢。
    // 起点恒按当日发送：窗口必须包住班次，次日起点的班次这个表单表达不了，由后端的 NotContainingShift 兜住
    punchWindowStart: toDayTimeSpan(value.punchWindowStart, false),
    punchWindowEnd: toDayTimeSpan(value.punchWindowEnd, value.punchWindowEndNextDay),
    segments: visibility.segments
      ? value.segments.map((segment, index) => ({
          index,
          start: toDayTimeSpan(segment.start, segment.startNextDay),
          end: toDayTimeSpan(segment.end, segment.endNextDay),
        }))
      : [],
    restBreaks: visibility.segments
      ? value.restBreaks.map((rest) => ({
          start: toDayTimeSpan(rest.start, rest.startNextDay),
          end: toDayTimeSpan(rest.end, rest.endNextDay),
        }))
      : [],
    requiredPunchCount: visibility.flexible ? Number(value.requiredPunchCount) : undefined,
    flexInStart: visibility.flexible ? toTimeSpan(value.flexInStart) : undefined,
    flexInEnd: visibility.flexible ? toTimeSpan(value.flexInEnd) : undefined,
    workDurationMinutes: visibility.flexible ? value.workDurationMinutes : undefined,
    lunchStart: visibility.rest ? toTimeSpan(value.lunchStart) : undefined,
    lunchEnd: visibility.rest ? toTimeSpan(value.lunchEnd) : undefined,
    effectiveFrom: effectiveFromOf(value),
    undatedVersion: undatedVersionOf(value),
  };
}

/** 时刻框旁边的「次日」：跨零点的时刻用它，比单独一行开关更贴近它修饰的那个时刻。 */
function NextDayCheck(props: { id: string; checked: boolean; onChange: (checked: boolean) => void }) {
  const L = useLocalization();
  return (
    <label className="flex h-9 shrink-0 items-center gap-1.5 text-sm text-muted-foreground">
      <Checkbox id={props.id} checked={props.checked} onCheckedChange={(checked) => props.onChange(checked === true)} />
      {L("App::NextDay")}
    </label>
  );
}

function ShiftsPage() {
  const L = useLocalization();

  const sheet = useAbpSheet(shiftService, {
    emptyValues: EMPTY_VALUES,
    toValues,
    toCreate: toInput,
    toUpdate: toInput,
    schema: () => createShiftSchema(L),
    // 新建态给宾语；编辑/查看态以记录名称领衔，编码是第二个标识，放副标题。
    title: (mode, record) =>
      mode === "create" ? L("App::ShiftCreateTitle") : (record?.name ?? ""),
    subtitle: (mode, record) => (mode === "create" ? undefined : (record?.code ?? undefined)),
  });

  const versions = usePolicyVersionActions({
    open: sheet.open,
    close: sheet.close,
    record: sheet.record,
    mode: sheet.mode,
    fetchVersion: getApiAttendanceShiftsIdVersion,
    deleteVersion: deleteApiAttendanceShiftsIdVersion,
    listKey: getGetApiAttendanceShiftsQueryKey,
  });

  const t = useAbpTable(shiftService, {
    columns,
    query: { defaults: { Filter: "" } },
    onOpen: versions.openFromList,
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Shifts")}</h1>

      <t.Table>
        <t.QueryForm>
          <t.queryForm.AppField name="Filter">
            {(field) => <field.TextField label={L("App::ShiftName")} />}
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
            {(values) => <ShiftOverview values={values} />}
          </sheet.form.Subscribe>
        ) : (
          <>
            <FormCard title={L("App::GroupSection:Basics")}>
              <FieldLayout className="grid grid-cols-[repeat(auto-fit,minmax(min(100%,200px),1fr))] gap-3">
        <sheet.form.AppField name="code">
                  {(field) => <field.TextField label={L("App::ShiftCode")} required />}
        </sheet.form.AppField>
        <sheet.form.AppField name="name">
                  {(field) => <field.TextField label={L("App::ShiftName")} required />}
        </sheet.form.AppField>
              </FieldLayout>
              <sheet.form.AppField name="colorIndex">
                {(field) => (
                  <div className="space-y-2">
                    <div className="text-sm font-medium">{L("App::ShiftColor")}</div>
                    <ToggleGroup
                      type="single"
                      spacing={1}
                      aria-label={L("App::ShiftColor")}
                      value={field.state.value ? String(field.state.value) : ""}
                      // 已有班次一定有颜色，再点当前项不清空；新建时清空即交给后端挑
                      onValueChange={(next) => {
                        if (next || sheet.mode === "create") field.handleChange(Number(next) || 0);
                      }}
                    >
                      {SHIFT_COLORS.map((color) => (
                        <ToggleGroupItem
                          key={color}
                          value={String(color)}
                          aria-label={L("App::ShiftColor:Option", color)}
                          className="size-9 min-w-9 p-0.5 hover:bg-transparent data-[state=on]:bg-transparent data-[state=on]:ring-2 data-[state=on]:ring-ring"
                        >
                          <span
                            className={cn(
                              "flex size-full items-center justify-center rounded text-xs tabular-nums",
                              shiftColorClass(color),
                            )}
                          >
                            {color}
                          </span>
                        </ToggleGroupItem>
                      ))}
                    </ToggleGroup>
                    <FieldHint>{L("App::ShiftEdit:ColorHint")}</FieldHint>
                  </div>
                )}
              </sheet.form.AppField>
        <sheet.form.AppField name="type">
          {(field) => (
                  <div className="space-y-2">
                    <div className="text-sm font-medium">{L("App::ShiftType")}</div>
                    <ToggleGroup
                      type="single"
                      variant="outline"
                      size="sm"
                      spacing={1}
                      aria-label={L("App::ShiftType")}
                      disabled={sheet.mode !== "create"}
                      value={field.state.value}
                      // 单选不允许落空：再次点击当前项会回传空串
                      onValueChange={(next) => {
                        if (next) field.handleChange(next);
                      }}
                    >
                      {TYPE_OPTIONS.map((option) => (
                        <ToggleGroupItem key={option.value} value={option.value}>
                          {L(option.labelKey)}
                        </ToggleGroupItem>
                      ))}
                    </ToggleGroup>
                    <FieldHint>{L("App::ShiftEdit:TypeHint")}</FieldHint>
                  </div>
            )}
          </sheet.form.AppField>
            </FormCard>

            <sheet.form.Subscribe selector={(state) => state.values}>
              {(values) => {
                const timeline = shiftTimeline(values);
                return (
                  <FormCard title={L("App::ShiftEdit:Preview")} description={L("App::ShiftEdit:PreviewHint")}>
                    {timeline ? (
                      <ShiftTimelineView timeline={timeline} />
                    ) : (
                      <FieldHint>{L("App::ShiftEdit:PreviewEmpty")}</FieldHint>
                    )}
                  </FormCard>
                    );
                  }}
                </sheet.form.Subscribe>

            <sheet.form.Subscribe selector={(state) => state.values.type}>
              {(type) => {
                const visibility = shiftFieldVisibility(type);
                return (
            <>
                    {visibility.segments && (
                      <FormCard title={L("App::Segments")} description={L("App::ShiftEdit:SegmentsHint")}>
                <sheet.form.AppField name="segments" mode="array">
                  {(segmentsField) => (
                            <div className="-mx-4 -mb-4">
                              <div className="overflow-x-auto border-t">
                                <table className="w-full min-w-[30rem] text-sm [&_[data-slot=field-label]]:sr-only">
                                  <thead>
                                    <tr className="border-b bg-muted/50 text-left text-xs text-muted-foreground">
                                      <th className="w-20 px-4 py-2 font-normal" />
                                      <th className="px-2 py-2 font-normal">{L("App::ShiftView:ClockIn")}</th>
                                      <th className="px-2 py-2 font-normal">{L("App::ShiftView:ClockOut")}</th>
                                      <th className="w-12" />
                                    </tr>
                                  </thead>
                                  <tbody>
                                    {segmentsField.state.value.map((_: SegmentValue, index: number) => (
                        // 段没有稳定标识，位置就是它的身份：删除靠索引，重排会重编号
                                      <tr key={`segment-${index}`} className="border-b align-top last:border-b-0">
                                        <td className="px-4 py-3.5 text-muted-foreground">
                                          {L("App::ShiftView:SegmentNo", index + 1)}
                                        </td>
                                        <td className="px-2 py-1.5">
                                          <div className="flex items-center gap-2">
                                            <div className="min-w-0 flex-1">
                                <sheet.form.AppField name={`segments[${index}].start`}>
                                                {(field) => <field.TimeField label={L("App::ShiftView:ClockIn")} />}
                                              </sheet.form.AppField>
                                            </div>
                                            <sheet.form.AppField name={`segments[${index}].startNextDay`}>
                                  {(field) => (
                                                <NextDayCheck
                                                  id={field.name}
                                                  checked={field.state.value}
                                                  onChange={field.handleChange}
                                                />
                                  )}
                                </sheet.form.AppField>
                              </div>
                                        </td>
                                        <td className="px-2 py-1.5">
                                          <div className="flex items-center gap-2">
                                            <div className="min-w-0 flex-1">
                                <sheet.form.AppField name={`segments[${index}].end`}>
                                                {(field) => <field.TimeField label={L("App::ShiftView:ClockOut")} />}
                                              </sheet.form.AppField>
                                            </div>
                                            <sheet.form.AppField name={`segments[${index}].endNextDay`}>
                                  {(field) => (
                                                <NextDayCheck
                                                  id={field.name}
                                                  checked={field.state.value}
                                                  onChange={field.handleChange}
                                                />
                                  )}
                                </sheet.form.AppField>
                              </div>
                                        </td>
                                        <td className="py-1.5 pr-2">
                              <Button
                                type="button"
                                variant="ghost"
                                size="icon"
                                aria-label={L("App::RemoveSegment")}
                                onClick={() => segmentsField.removeValue(index)}
                              >
                                            <Trash2 width={14} height={14} />
                              </Button>
                                        </td>
                                      </tr>
                                    ))}
                                  </tbody>
                                </table>
                            </div>
                              <div className="flex flex-wrap items-center gap-3 border-t px-4 py-3">
                        <Button
                          type="button"
                          variant="outline"
                          onClick={() =>
                            segmentsField.pushValue({
                              start: "",
                              startNextDay: false,
                              end: "",
                              endNextDay: false,
                            })
                          }
                        >
                                  <Plus width={14} height={14} />
                          {L("App::AddSegment")}
                        </Button>
                                <FieldHint>{L("App::ShiftEdit:SegmentsLimit")}</FieldHint>
                              </div>
                            </div>
                  )}
                </sheet.form.AppField>
                      </FormCard>
              )}

                    {visibility.flexible && (
                      <FormCard title={L("App::ShiftEdit:Flex")} description={L("App::ShiftEdit:FlexHint")}>
                        <div className="-mx-4 -mb-4 divide-y border-t">
                          <RuleRow label={L("App::ShiftEdit:ArriveRange")}>
                            <sheet.form.AppField name="flexInStart">
                              {(field) => <field.TimeField label={L("App::ShiftEdit:Earliest")} />}
                            </sheet.form.AppField>
                            <sheet.form.AppField name="flexInEnd">
                              {(field) => <field.TimeField label={L("App::ShiftEdit:Latest")} />}
                            </sheet.form.AppField>
                          </RuleRow>
                          <RuleRow label={L("App::ShiftEdit:NetWork")} hint={L("App::ShiftEdit:NetWorkHint")}>
                            <sheet.form.AppField name="workDurationMinutes">
                              {(field) => <field.NumberField label={L("App::WorkDurationMinutes")} required />}
                            </sheet.form.AppField>
                  <sheet.form.AppField name="requiredPunchCount">
                    {(field) => (
                      <field.SelectField
                        label={L("App::RequiredPunchCount")}
                        options={REQUIRED_PUNCH_COUNTS.map((value) => ({
                          value,
                          label: L(`App::RequiredPunchCount:${value}`),
                        }))}
                        required
                      />
                    )}
                  </sheet.form.AppField>
                          </RuleRow>
                        </div>
                      </FormCard>
                    )}

                    <FormCard title={L("App::ShiftEdit:Judge")} description={L("App::ShiftEdit:JudgeHint")}>
                      <div className="-mx-4 -mb-4 divide-y border-t">
                        <RuleRow
                          label={L("App::ShiftEdit:Tolerance")}
                          hint={L(type === "2" ? "App::ShiftEdit:ToleranceFreeHint" : "App::ShiftEdit:ToleranceHint")}
                        >
                          <sheet.form.AppField name="lateToleranceMinutes">
                            {(field) => <field.NumberField label={L("App::LateToleranceMinutes")} required />}
                  </sheet.form.AppField>
                          <sheet.form.AppField name="earlyLeaveToleranceMinutes">
                            {(field) => <field.NumberField label={L("App::EarlyLeaveToleranceMinutes")} required />}
                  </sheet.form.AppField>
                        </RuleRow>
                        {visibility.rest && (
                          <RuleRow
                            label={L("App::ShiftView:Lunch")}
                            hint={L(visibility.segments ? "App::ShiftEdit:LunchHint" : "App::ShiftEdit:LunchHintFlex")}
                          >
                  <sheet.form.AppField name="lunchStart">
                              {(field) => <field.TimeField label={L("App::ShiftEdit:Start")} />}
                            </sheet.form.AppField>
                            <sheet.form.AppField name="lunchEnd">
                              {(field) => <field.TimeField label={L("App::ShiftEdit:End")} />}
                            </sheet.form.AppField>
                          </RuleRow>
                        )}
                        {visibility.segments && (
                          <RuleRow label={L("App::ShiftView:Breaks")} hint={L("App::ShiftEdit:BreaksHint")}>
                            <sheet.form.AppField name="restBreaks" mode="array">
                              {(breaksField) => (
                                <div className="space-y-3 sm:col-span-2">
                                  {breaksField.state.value.map((_: SegmentValue, index: number) => (
                                    // 休息段没有稳定标识，位置就是它的身份
                                    <div key={`break-${index}`} className="grid gap-3 sm:grid-cols-2">
                                      <div className="flex items-end gap-2">
                                        <div className="min-w-0 flex-1">
                                          <sheet.form.AppField name={`restBreaks[${index}].start`}>
                                            {(field) => <field.TimeField label={L("App::ShiftEdit:Start")} />}
                                          </sheet.form.AppField>
                                        </div>
                                        <sheet.form.AppField name={`restBreaks[${index}].startNextDay`}>
                                          {(field) => (
                                            <NextDayCheck
                                              id={field.name}
                                              checked={field.state.value}
                                              onChange={field.handleChange}
                                            />
                                          )}
                                        </sheet.form.AppField>
                                      </div>
                                      <div className="flex items-end gap-2">
                                        <div className="min-w-0 flex-1">
                                          <sheet.form.AppField name={`restBreaks[${index}].end`}>
                                            {(field) => <field.TimeField label={L("App::ShiftEdit:End")} />}
                                          </sheet.form.AppField>
                                        </div>
                                        <sheet.form.AppField name={`restBreaks[${index}].endNextDay`}>
                                          {(field) => (
                                            <NextDayCheck
                                              id={field.name}
                                              checked={field.state.value}
                                              onChange={field.handleChange}
                                            />
                                          )}
                                        </sheet.form.AppField>
                                        <Button
                                          type="button"
                                          variant="ghost"
                                          size="icon"
                                          aria-label={L("App::ShiftEdit:RemoveBreak")}
                                          onClick={() => breaksField.removeValue(index)}
                                        >
                                          <Trash2 width={14} height={14} />
                                        </Button>
                                      </div>
                                    </div>
                                  ))}
                                  <Button
                                    type="button"
                                    variant="outline"
                                    onClick={() =>
                                      breaksField.pushValue({
                                        start: "",
                                        startNextDay: false,
                                        end: "",
                                        endNextDay: false,
                                      })
                                    }
                                  >
                                    <Plus width={14} height={14} />
                                    {L("App::ShiftEdit:AddBreak")}
                                  </Button>
                                </div>
                              )}
                            </sheet.form.AppField>
                          </RuleRow>
                        )}
                        <RuleRow label={L("App::ShiftView:Overtime")} hint={L("App::ShiftEdit:OvertimeHint")}>
                          <div className="flex items-end gap-2">
                            <div className="min-w-0 flex-1">
                              <sheet.form.AppField name="overtimeStartTime">
                                {(field) => <field.TimeField label={L("App::ShiftEdit:Time")} />}
                              </sheet.form.AppField>
                            </div>
                            <sheet.form.AppField name="overtimeStartTimeNextDay">
                    {(field) => (
                                <NextDayCheck
                                  id={field.name}
                                  checked={field.state.value}
                                  onChange={field.handleChange}
                      />
                    )}
                  </sheet.form.AppField>
                          </div>
                        </RuleRow>
                      </div>
                    </FormCard>

                    <FormCard title={L("App::PunchWindow")} description={L("App::ShiftEdit:WindowHint")}>
                      <sheet.form.Subscribe
                        selector={(state) => shiftTimeline({ ...state.values, type: "2" })?.window ?? null}
                      >
                        {(window) => (
                          <div className="-mx-4 divide-y border-y">
                            <RuleRow
                              label={L("App::ShiftEdit:Range")}
                              hint={
                                window
                                  ? L("App::ShiftEdit:WindowLength", durationText(L, window[1] - window[0]))
                                  : undefined
                              }
                            >
                              <sheet.form.AppField name="punchWindowStart">
                                {(field) => <field.TimeField label={L("App::ShiftEdit:Earliest")} />}
                              </sheet.form.AppField>
                              <div className="flex items-end gap-2">
                                <div className="min-w-0 flex-1">
                                  <sheet.form.AppField name="punchWindowEnd">
                                    {(field) => <field.TimeField label={L("App::ShiftEdit:Latest")} />}
                                  </sheet.form.AppField>
                                </div>
                                <sheet.form.AppField name="punchWindowEndNextDay">
                    {(field) => (
                                    <NextDayCheck
                                      id={field.name}
                                      checked={field.state.value}
                                      onChange={field.handleChange}
                      />
                    )}
                  </sheet.form.AppField>
                              </div>
                            </RuleRow>
                          </div>
              )}
                      </sheet.form.Subscribe>
                      {type === "2" && <FieldHint>{L("App::PunchWindowHintFree")}</FieldHint>}
                    </FormCard>
            </>
                );
              }}
        </sheet.form.Subscribe>
          </>
        )}
      </sheet.Sheet>
    </section>
  );
}
