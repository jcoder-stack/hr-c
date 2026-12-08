import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import type { ReactNode } from "react";
import {
  getGetApiAttendanceRequestPoliciesQueryKey,
  useDeleteApiAttendanceRequestPoliciesId,
  useGetApiAttendanceRequestPolicies,
  usePostApiAttendanceRequestPolicies,
  usePutApiAttendanceRequestPoliciesId,
} from "@/api/endpoints/request-policy/request-policy";
import type {
  JcStackAttendancePolicyRequestPolicyDto,
  ListResultDtoOfRequestPolicyDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { FormCard } from "@/components/form/form-card";
import { RuleRow } from "@/components/form/rule-row";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import {
  createRequestPolicySchema,
  DURATION_BASIS_KEYS,
  DAY_MINIMUM_KEYS,
  DURATION_UNIT_KEYS,
  EMPTY_REQUEST_POLICY_VALUES,
  enumOptions,
  LEAVE_TYPE_KEYS,
  REQUEST_KIND_KEYS,
  ROUNDING_MODE_KEYS,
  toInput,
  toValues,
} from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import {
  PolicyTrialCard,
  RequestPolicyOverview,
} from "@/routes/_layout/_authed/request-policies/-request-policy-overview";
import { isByDay, isUnrounded } from "@/routes/_layout/_authed/request-policies/-request-policy-trial";

/** 这两列只对请假有值，外出与出差留破折号；`col.enum` 不认这种条件列，所以自己翻一次词条。 */
function LeaveOnlyEnum(props: {
  kind: number | undefined;
  value: number | undefined;
  map: Record<number, string>;
}) {
  const L = useLocalization();
  if (props.kind !== LEAVE_KIND || props.value === undefined) return "—";
  const key = props.map[props.value];
  return key ? L(key) : String(props.value);
}

const LEAVE_KIND = 0;
const DAY_UNIT = 1;

/** 按天的口径分钟起步、步长、取整方向不生效，显示「—」；起步一格改写按天起步。 */
function MinuteRule(props: { row: JcStackAttendancePolicyRequestPolicyDto; value: ReactNode }) {
  const { row } = props;
  if (row.kind !== LEAVE_KIND || row.unit !== DAY_UNIT) return props.value;
  return "—";
}

function RoundingModeCell(props: { row: JcStackAttendancePolicyRequestPolicyDto }) {
  const L = useLocalization();
  const key = props.row.roundingMode === undefined ? undefined : ROUNDING_MODE_KEYS[props.row.roundingMode];
  return <MinuteRule row={props.row} value={key ? L(key) : "—"} />;
}

function MinimumCell(props: { row: JcStackAttendancePolicyRequestPolicyDto }) {
  const L = useLocalization();
  const { row } = props;
  if (row.kind === LEAVE_KIND && row.unit === DAY_UNIT) return L(DAY_MINIMUM_KEYS[row.minimumHalfDays ?? 0]);
  return row.minimumMinutes;
}

/** 几个互斥选项并排成一组按钮，选项少于五个时比下拉框一眼看得全。单选不允许落空：再次点击当前项会回传空串。 */
function Choice(props: {
  label: string;
  options: { value: string; label: string }[];
  value: string;
  onChange: (value: string) => void;
  disabled?: boolean;
}) {
  return (
    <ToggleGroup
      type="single"
      variant="outline"
      size="sm"
      spacing={1}
      aria-label={props.label}
      disabled={props.disabled}
      value={props.value}
      onValueChange={(next) => {
        if (next) props.onChange(next);
      }}
    >
      {props.options.map((option) => (
        <ToggleGroupItem key={option.value} value={option.value}>
          {option.label}
        </ToggleGroupItem>
      ))}
    </ToggleGroup>
  );
}

/** 卡片里一行单选：左边规则名，右边按钮组，下面一句当前选项的意思。 */
function ChoiceRow(props: { label: string; hint?: string; children: ReactNode }) {
  return (
    <div className="grid items-center gap-x-4 gap-y-1.5 px-4 py-3 sm:grid-cols-[128px_minmax(0,1fr)]">
      <span className="text-sm font-medium">{props.label}</span>
      <div>{props.children}</div>
      {props.hint && <p className="text-xs text-muted-foreground sm:col-start-2">{props.hint}</p>}
    </div>
  );
}

const col = createAbpColumns<JcStackAttendancePolicyRequestPolicyDto>();
const columns = [
  col.enum("kind", "App::RequestKind", { map: REQUEST_KIND_KEYS, enableSorting: false }),
  col.display({
    id: "leaveType",
    header: columnHeader("App::LeaveType"),
    cell: ({ row }) => (
      <LeaveOnlyEnum kind={row.original.kind} value={row.original.leaveType} map={LEAVE_TYPE_KEYS} />
    ),
  }),
  col.display({
    id: "durationBasis",
    header: columnHeader("App::DurationBasis"),
    cell: ({ row }) => (
      <LeaveOnlyEnum
        kind={row.original.kind}
        value={row.original.durationBasis}
        map={DURATION_BASIS_KEYS}
      />
    ),
  }),
  col.display({
    id: "unit",
    header: columnHeader("App::DurationUnit"),
    cell: ({ row }) => (
      <LeaveOnlyEnum kind={row.original.kind} value={row.original.unit} map={DURATION_UNIT_KEYS} />
    ),
  }),
  col.display({
    id: "minimumMinutes",
    header: columnHeader("App::MinimumMinutes"),
    cell: ({ row }) => <MinimumCell row={row.original} />,
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.display({
    id: "roundingMinutes",
    header: columnHeader("App::RoundingMinutes"),
    cell: ({ row }) => <MinuteRule row={row.original} value={row.original.roundingMinutes} />,
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.display({
    id: "roundingMode",
    header: columnHeader("App::RoundingMode"),
    cell: ({ row }) => <RoundingModeCell row={row.original} />,
  }),
  col.bool("deductLunch", "App::DeductLunch", { enableSorting: false }),
  col.bool("countOutsideShift", "App::CountOutsideShift", { enableSorting: false }),
];

export const Route = createFileRoute("/_layout/_authed/request-policies/")({
  beforeLoad: requirePermission(AttendancePermissions.RequestPolicies.Default),
  component: RequestPoliciesPage,
});

/**
 * 申请口径端点既不分页也不带查询参数，与 `createCrudService` 的 useList 契约有两处不匹配：
 * orval 对无参端点生成的第一个参数就是 options，直接绑会让参数错位；返回的 ListResultDto
 * 只有 items，而契约要 PagedResult 的 items 加 totalCount。
 *
 * 全表十来条，一次取回后在本地切页：totalCount 报全量、items 只给当前页，分页控件就真的生效。
 * 忽略 SkipCount 的话控件照常渲染、点了毫无反应，比没有分页更像数据出了问题。
 * 排序不在这里做——列上全都关了排序，端点也收不了 Sorting。
 */
function useRequestPolicyList(params: ListParams) {
  const query = useGetApiAttendanceRequestPolicies<ListResultDtoOfRequestPolicyDto>();
  const items = query.data?.items ?? [];
  const page = items.slice(params.SkipCount, params.SkipCount + params.MaxResultCount);
  return { ...query, data: { items: page, totalCount: items.length } };
}

// 端点无 Filter 参数，supportsFilter 必填 false，否则表格会渲染一个点了不生效的搜索框。
const requestPolicyService = createCrudService({
  useList: useRequestPolicyList,
  useCreate: usePostApiAttendanceRequestPolicies,
  useUpdate: usePutApiAttendanceRequestPoliciesId,
  useDelete: useDeleteApiAttendanceRequestPoliciesId,
  listKey: getGetApiAttendanceRequestPoliciesQueryKey,
  policy: AttendancePermissions.RequestPolicies.Default,
  supportsFilter: false,
});

function RequestPoliciesPage() {
  const L = useLocalization();

  const sheet = useAbpSheet(requestPolicyService, {
    emptyValues: EMPTY_REQUEST_POLICY_VALUES,
    toValues,
    toCreate: toInput,
    toUpdate: toInput,
    schema: () => createRequestPolicySchema(L),
    // 新建态给宾语；请假口径以假别唯一标识一条记录，编辑/查看态直接用假别名当标题，
    // 外出与出差以类型本身当标题。其余字段都是口径参数，没有第二个标识可放副标题。
    title: (mode, record) => {
      if (mode === "create") return L("App::RequestPolicyCreateTitle");
      if (record?.kind === 0) {
        const key = record.leaveType === undefined ? undefined : LEAVE_TYPE_KEYS[record.leaveType];
        return key === undefined ? "" : L(key);
      }
      const key = record?.kind === undefined ? undefined : REQUEST_KIND_KEYS[record.kind];
      return key === undefined ? "" : L(key);
    },
  });

  const t = useAbpTable(requestPolicyService, {
    columns,
    onOpen: sheet.open,
    row: { deleteConfirm: L("App::RequestPolicyDeleteConfirm") },
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::RequestPolicies")}</h1>

      <t.Table />

      <sheet.Sheet size="xl">
        <sheet.form.AppForm>
          <sheet.form.FormErrors />
        </sheet.form.AppForm>

        {sheet.readOnly ? (
          <sheet.form.Subscribe selector={(state) => state.values}>
            {(values) => <RequestPolicyOverview values={values} />}
          </sheet.form.Subscribe>
        ) : (
          <sheet.form.Subscribe selector={(state) => state.values}>
            {(values) => {
              const leave = values.kind === "0";
              const byDay = isByDay(values);
              // 类型与假别在后端唯一约束里，改它们等于换一条记录；编辑态锁死，新建态才可选
              const locked = sheet.mode === "edit";
              return (
                <>
                  <FormCard
                    title={L("App::PolicyEdit:Subject")}
                    description={locked ? L("App::PolicyEdit:SubjectLocked") : undefined}
                  >
                    <div className="grid grid-cols-[repeat(auto-fit,minmax(min(100%,220px),1fr))] items-start gap-3">
                      <sheet.form.AppField name="kind">
                        {(field) => (
                          <div className="space-y-2">
                            <div className="text-sm font-medium">{L("App::RequestKind")}</div>
                            <Choice
                              label={L("App::RequestKind")}
                              options={enumOptions(REQUEST_KIND_KEYS, L)}
                              value={field.state.value}
                              onChange={field.handleChange}
                              disabled={locked}
                            />
                          </div>
                        )}
                      </sheet.form.AppField>
                      {leave && (
                        <sheet.form.AppField name="leaveType">
                          {(field) => (
                            <field.SelectField
                              label={L("App::LeaveType")}
                              options={enumOptions(LEAVE_TYPE_KEYS, L)}
                              required
                              disabled={locked}
                            />
                          )}
                        </sheet.form.AppField>
                      )}
                    </div>
                  </FormCard>

                  {leave && (
                    <FormCard title={L("App::PolicyEdit:Measure")} description={L("App::PolicyView:UnitHint")}>
                      <div className="-mx-4 -mb-4 divide-y border-t">
                        <ChoiceRow label={L("App::DurationUnit")}>
                          <sheet.form.AppField name="unit">
                            {(field) => (
                              <Choice
                                label={L("App::DurationUnit")}
                                options={[
                                  { value: "0", label: L("App::PolicyEdit:ByHour") },
                                  { value: "1", label: L("App::PolicyEdit:ByDay") },
                                ]}
                                value={field.state.value}
                                onChange={field.handleChange}
                              />
                            )}
                          </sheet.form.AppField>
                        </ChoiceRow>
                        <ChoiceRow
                          label={L("App::PolicyView:RestDay")}
                          hint={L(
                            values.durationBasis === "1"
                              ? "App::PolicyEdit:RestCountedHint"
                              : "App::PolicyView:RestSkippedHint",
                          )}
                        >
                          <sheet.form.AppField name="durationBasis">
                            {(field) => (
                              <Choice
                                label={L("App::PolicyView:RestDay")}
                                options={[
                                  { value: "0", label: L("App::PolicyView:RestSkipped") },
                                  { value: "1", label: L("App::PolicyView:RestCounted") },
                                ]}
                                value={field.state.value}
                                onChange={field.handleChange}
                              />
                            )}
                          </sheet.form.AppField>
                        </ChoiceRow>
                      </div>
                    </FormCard>
                  )}

                  {/* 按天计量的假起步按天配，分钟起步与取整不生效，不让人以为它们还管用 */}
                  {byDay ? (
                    <FormCard title={L("App::PolicyEdit:DayMinimum")}>
                      <div className="-mx-4 -mb-4 divide-y border-t">
                        <ChoiceRow
                          label={L("App::PolicyEdit:AtLeast")}
                          hint={L(
                            { "1": "App::PolicyView:DayHalfHint", "2": "App::PolicyView:DayWholeHint" }[
                              values.minimumHalfDays
                            ] ?? "App::PolicyView:DayNoneHint",
                          )}
                        >
                          <sheet.form.AppField name="minimumHalfDays">
                            {(field) => (
                              <Choice
                                label={L("App::DayMinimum")}
                                options={enumOptions(DAY_MINIMUM_KEYS, L)}
                                value={field.state.value}
                                onChange={field.handleChange}
                              />
                            )}
                          </sheet.form.AppField>
                        </ChoiceRow>
                      </div>
                    </FormCard>
                  ) : (
                    <FormCard title={L("App::PolicyEdit:MinimumRounding")}>
                      <div className="-mx-4 -mb-4 divide-y border-t">
                        <RuleRow label={L("App::PolicyView:Minimum")} hint={L("App::PolicyEdit:MinimumHint")}>
                          <sheet.form.AppField name="minimumMinutes">
                            {(field) => <field.NumberField label={L("App::MinimumMinutes")} required />}
                          </sheet.form.AppField>
                        </RuleRow>
                        <RuleRow label={L("App::PolicyView:Rounding")} hint={L("App::PolicyEdit:RoundingHint")}>
                          <sheet.form.AppField name="roundingMinutes">
                            {(field) => <field.NumberField label={L("App::RoundingMinutes")} required />}
                          </sheet.form.AppField>
                          {!isUnrounded(values) && (
                            <sheet.form.AppField name="roundingMode">
                              {(field) => (
                                <div className="space-y-2">
                                  <div className="text-sm font-medium">{L("App::RoundingMode")}</div>
                                  <Choice
                                    label={L("App::RoundingMode")}
                                    options={enumOptions(ROUNDING_MODE_KEYS, L)}
                                    value={field.state.value}
                                    onChange={field.handleChange}
                                  />
                                </div>
                              )}
                            </sheet.form.AppField>
                          )}
                        </RuleRow>
                      </div>
                    </FormCard>
                  )}

                  <FormCard title={L("App::PolicyEdit:Deduct")}>
                    <div className="space-y-4">
                      <sheet.form.AppField name="deductLunch">
                        {(field) => (
                          <field.SwitchField label={L("App::DeductLunch")} description={L("App::PolicyEdit:LunchHint")} />
                        )}
                      </sheet.form.AppField>
                      {leave && !byDay && (
                        <sheet.form.AppField name="countOutsideShift">
                          {(field) => (
                            <field.SwitchField
                              label={L("App::PolicyEdit:OutsideLabel")}
                              description={L("App::CountOutsideShiftHint")}
                            />
                          )}
                        </sheet.form.AppField>
                      )}
                    </div>
                  </FormCard>

                  {/* 假别没选时试算没有对象，等选了再出 */}
                  {(!leave || values.leaveType !== "") && <PolicyTrialCard values={values} />}
                </>
              );
            }}
          </sheet.form.Subscribe>
        )}
      </sheet.Sheet>
    </section>
  );
}
