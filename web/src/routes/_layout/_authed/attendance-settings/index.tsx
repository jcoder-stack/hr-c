import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useStore } from "@tanstack/react-form";
import { createFileRoute } from "@tanstack/react-router";
import { Search } from "lucide-react";
import { type ReactNode, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  putApiAttendanceSettings,
  useGetApiAttendanceSettings,
} from "@/api/endpoints/attendance-settings/attendance-settings";
import type { JcStackAttendanceSettingsAttendanceSettingsDto } from "@/api/models";
import { requirePermission } from "@/auth";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { type Status, StatusBadge } from "@/components/abp/table/status-badge";
import { useAttendanceGroupOptions } from "@/components/attendance/lookups";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
import { TimeInput } from "@/components/form/time-input";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { FieldError } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { Switch } from "@/components/ui/switch";
import { Toggle } from "@/components/ui/toggle";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import {
  createSettingsSchema,
  type SettingsFormValues,
  toInput,
  toValues,
} from "@/routes/_layout/_authed/attendance-settings/-settings-form";
import {
  changedSettings,
  effectsOf,
  isPenaltyLadderOn,
  isRuleOn,
  LEAVE_COLUMNS,
  labelKeyOf,
  PENALTY_LADDER,
  SETTING_SECTIONS,
  type SettingEffect,
  type SettingRowMeta,
  type SettingSectionMeta,
  sectionKeys,
  sectionRuleTally,
} from "@/routes/_layout/_authed/attendance-settings/-settings-layout";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { enumOptions, LEAVE_TYPE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";

export const Route = createFileRoute("/_layout/_authed/attendance-settings/")({
  beforeLoad: requirePermission(AttendancePermissions.Settings.Default),
  component: AttendanceSettingsPage,
});

function AttendanceSettingsPage() {
  const L = useLocalization();
  const query = useGetApiAttendanceSettings();

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::AttendanceSettings")}</h1>

      {query.isError ? (
        <FormErrorSummary errors={[L("Crud:OperationFailed")]} />
      ) : query.data ? (
        <SettingsForm settings={query.data} />
      ) : (
        <div className="space-y-4 rounded-lg border bg-card p-4">
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
        </div>
      )}
    </section>
  );
}

const EFFECT_BADGE: Record<SettingEffect, { status: Status; text: string }> = {
  recalc: { status: "warning", text: "App::SettingsEffect:Recalc" },
  summarize: { status: "info", text: "App::SettingsEffect:Summarize" },
  export: { status: "neutral", text: "App::SettingsEffect:Export" },
};

function EffectBadge({ effect }: { effect: SettingEffect }) {
  const L = useLocalization();
  const badge = EFFECT_BADGE[effect];
  return <StatusBadge status={badge.status}>{L(badge.text)}</StatusBadge>;
}

/** `form.AppField` 在联合键下推不出具体值类型，控件只用到这几项。 */
interface SettingField<T> {
  name: string;
  state: { value: T; meta: { errors: unknown[] } };
  handleChange: (value: T) => void;
  handleBlur: () => void;
}

function fieldErrors(errors: unknown[]): { message?: string }[] {
  return errors.map((e) => (typeof e === "string" ? { message: e } : (e as { message?: string })));
}

/**
 * 数字框：清空时可空字段写 null（不限），必填字段写 NaN 交给校验拦下——空串裸转 Number 是 0，
 * 会把「清空了」写成「改成 0」。
 */
function NumberInput(props: {
  field: SettingField<number | null>;
  nullable?: boolean;
  step?: string;
  label: string;
  className?: string;
}) {
  const L = useLocalization();
  const { field } = props;
  const value = field.state.value;
  const empty = value === null || Number.isNaN(value);
  return (
    <Input
      id={field.name}
      name={field.name}
      type="number"
      step={props.step}
      aria-label={props.label}
      aria-invalid={field.state.meta.errors.length > 0 || undefined}
      placeholder={props.nullable ? L("App::SettingsUnlimited") : undefined}
      className={cn("w-24 text-right tabular-nums", props.className)}
      value={empty ? "" : String(value)}
      onBlur={field.handleBlur}
      onChange={(event) => {
        const raw = event.target.value;
        if (raw.trim() === "") {
          field.handleChange(props.nullable ? null : Number.NaN);
          return;
        }
        field.handleChange(Number(raw));
      }}
    />
  );
}

/** 拿到后端设置才挂载：defaultValues 只在首渲时读取，之后数据变化不会重置表单。 */
function SettingsForm({ settings }: { settings: JcStackAttendanceSettingsAttendanceSettingsDto }) {
  const L = useLocalization();
  const groupOptions = useAttendanceGroupOptions(settings.defaultAttendanceGroupId);
  const leaveTypeOptions = useMemo(() => enumOptions(LEAVE_TYPE_KEYS, L), [L]);
  const payTypeOptions = useMemo(() => enumOptions(PAY_TYPE_KEYS, L), [L]);
  const [saved, setSaved] = useState(() => toValues(settings));
  const [search, setSearch] = useState("");
  const [onlyOn, setOnlyOn] = useState(false);
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(() => new Set());

  const form = useAppForm(
    abpFormOptions({
      defaultValues: saved,
      schema: createSettingsSchema(L),
      submit: async (value: SettingsFormValues) => {
        await putApiAttendanceSettings(toInput(value));
        form.reset(value);
        setSaved(value);
      },
      onSuccess: () => toast.success(L("Crud:Saved")),
    }),
  );

  const values = useStore(form.store, (state) => state.values);
  const changed = useMemo(() => changedSettings(values, saved), [values, saved]);
  const changedSet = useMemo(() => new Set<string>(changed), [changed]);
  const effects = useMemo(() => effectsOf(changed), [changed]);

  const needle = search.trim().toLowerCase();
  const matches = (...texts: string[]) =>
    needle === "" || texts.some((text) => text.toLowerCase().includes(needle));

  const toggleDetail = (id: string) =>
    setExpanded((current) => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  const rowVisible = (section: SettingSectionMeta, row: SettingRowMeta) =>
    (!onlyOn || !row.rule || isRuleOn(values[row.key])) &&
    matches(L(section.title), L(labelKeyOf(row.key)), L(row.brief), row.detail ? L(row.detail) : "");

  const blockVisible = (section: SettingSectionMeta) => {
    if (section.block === "leaveMatrix") {
      return (
        (!onlyOn || LEAVE_COLUMNS.some((key) => values[key].length > 0)) &&
        matches(
          L(section.title),
          ...LEAVE_COLUMNS.map((key) => L(labelKeyOf(key))),
          ...leaveTypeOptions.map((option) => option.label),
        )
      );
    }
    if (section.block === "penaltyLadder") {
      return (
        (!onlyOn || isPenaltyLadderOn(values)) &&
        matches(L(section.title), L("App::SettingsPenaltyLadder"), L("App::SettingsPenaltyLadderBrief"))
      );
    }
    return false;
  };

  const detailToggle = (id: string) => (
    <button
      type="button"
      className="ml-1.5 text-xs text-primary hover:underline focus-visible:underline focus-visible:outline-none"
      aria-expanded={expanded.has(id)}
      onClick={() => toggleDetail(id)}
    >
      {L(expanded.has(id) ? "App::SettingsCollapse" : "App::SettingsExplain")}
    </button>
  );

  const rowFrame = (props: {
    id: string;
    changed: boolean;
    hidden?: boolean;
    label: string;
    brief: string;
    detail?: string;
    effect?: SettingEffect;
    control: ReactNode;
    errors?: unknown[];
    below?: ReactNode;
  }) => (
    <div
      hidden={props.hidden}
      className={cn(
        "border-l-2 py-3 pr-4 pl-3.5",
        props.changed ? "border-l-status-warning" : "border-l-transparent",
      )}
    >
      <div className="flex flex-wrap items-center justify-between gap-x-6 gap-y-2">
        <div className="min-w-0 flex-1 basis-72">
          <div className="flex flex-wrap items-center gap-2">
            <label htmlFor={props.id} className="text-sm font-medium">
              {props.label}
            </label>
            {props.effect && <EffectBadge effect={props.effect} />}
          </div>
          <p className="mt-0.5 text-sm text-muted-foreground">
            {props.brief}
            {props.detail !== undefined && detailToggle(props.id)}
          </p>
        </div>
        <div className="flex shrink-0 items-center gap-2">{props.control}</div>
      </div>
      {props.detail !== undefined && expanded.has(props.id) && (
        <p className="mt-2 max-w-[68ch] text-sm leading-relaxed text-muted-foreground">{props.detail}</p>
      )}
      {props.below}
      {props.errors && props.errors.length > 0 && (
        <FieldError className="mt-1.5" errors={fieldErrors(props.errors)} />
      )}
    </div>
  );

  const control = (row: SettingRowMeta, raw: SettingField<unknown>) => {
    const label = L(labelKeyOf(row.key));
    switch (row.kind) {
      case "switch": {
        const field = raw as SettingField<boolean>;
        return (
          <>
            <span className="text-xs text-muted-foreground">
              {L(field.state.value ? "App::SettingsOn" : "App::SettingsOff")}
            </span>
            <Switch
              id={field.name}
              checked={field.state.value}
              onCheckedChange={(checked: boolean) => field.handleChange(checked)}
            />
          </>
        );
      }
      case "number":
      case "nullableNumber": {
        const field = raw as SettingField<number | null>;
        const minutes = field.state.value;
        const hours =
          row.key === "standardWorkdayMinutes" && typeof minutes === "number" && minutes > 0
            ? L("App::SettingsHoursEquals", Math.round((minutes / 60) * 100) / 100)
            : null;
        return (
          <>
            {hours && <span className="text-sm text-muted-foreground tabular-nums">{hours}</span>}
            <NumberInput field={field} nullable={row.kind === "nullableNumber"} step={row.step} label={label} />
          </>
        );
      }
      case "time": {
        const field = raw as SettingField<string>;
        return (
          <TimeInput
            id={field.name}
            name={field.name}
            className="w-24 bg-background"
            aria-label={label}
            aria-invalid={field.state.meta.errors.length > 0 || undefined}
            value={field.state.value}
            onBlur={field.handleBlur}
            onChange={field.handleChange}
          />
        );
      }
      case "select": {
        const field = raw as SettingField<string>;
        return (
          <Select value={field.state.value} onValueChange={(value) => field.handleChange(value)}>
            <SelectTrigger id={field.name} className="w-64" aria-label={label}>
              {/* Radix 把空串当作未选，给「不指定」本身的文字当 placeholder，触发器才不显示空白 */}
              <SelectValue placeholder={L("App::None")} />
            </SelectTrigger>
            <SelectContent>
              {[{ value: "", label: L("App::None") }, ...groupOptions].map((option) => (
                <SelectItem key={option.value} value={option.value}>
                  {option.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        );
      }
      case "text": {
        const field = raw as SettingField<string>;
        return (
          <Input
            id={field.name}
            name={field.name}
            className="w-72 max-w-full"
            aria-label={label}
            aria-invalid={field.state.meta.errors.length > 0 || undefined}
            value={field.state.value}
            onBlur={field.handleBlur}
            onChange={(event) => field.handleChange(event.target.value)}
          />
        );
      }
      case "payTypes": {
        const field = raw as SettingField<string[]>;
        // 用勾选框而不是分段按钮：分段按钮的选中态只是底色略深，选了哪几项一眼看不出
        return (
          <div id={field.name} role="group" aria-label={label} className="flex flex-wrap gap-x-4 gap-y-2">
            {payTypeOptions.map((option) => {
              const checked = field.state.value.includes(option.value);
              return (
                <label
                  key={option.value}
                  className={cn(
                    "flex cursor-pointer items-center gap-1.5 text-sm",
                    !checked && "text-muted-foreground",
                  )}
                >
                  <Checkbox
                    checked={checked}
                    onCheckedChange={(next) =>
                      field.handleChange(
                        next === true
                          ? [...field.state.value, option.value]
                          : field.state.value.filter((value) => value !== option.value),
                      )
                    }
                  />
                  {option.label}
                </label>
              );
            })}
          </div>
        );
      }
    }
  };

  const renderRow = (section: SettingSectionMeta, row: SettingRowMeta) => (
    <form.AppField key={row.key} name={row.key}>
      {(field) =>
        rowFrame({
          id: row.key,
          changed: changedSet.has(row.key),
          hidden: !rowVisible(section, row),
          label: L(labelKeyOf(row.key)),
          brief: L(row.brief),
          detail: row.detail ? L(row.detail) : undefined,
          effect: row.effect !== section.effect ? row.effect : undefined,
          control: control(row, field as unknown as SettingField<unknown>),
          errors: field.state.meta.errors,
        })
      }
    </form.AppField>
  );

  const leaveMatrix = (section: SettingSectionMeta) => (
    <div key="leaveMatrix" hidden={!blockVisible(section)} className="px-4 py-3">
      <p className="text-sm text-muted-foreground">
        {L("App::SettingsLeaveMatrixBrief")}
        {detailToggle("leaveMatrix")}
      </p>
      {expanded.has("leaveMatrix") && (
        <div className="mt-2 max-w-[68ch] space-y-1.5 text-sm leading-relaxed text-muted-foreground">
          <p>{L("App::LeaveTypesCountedAsAttendanceHint")}</p>
          <p>{L("App::LeaveTypesCountedAsAttendanceGeneralHourlyWeekdayHint")}</p>
        </div>
      )}
      <div className="mt-3 overflow-x-auto rounded-md border">
        <table className="w-full text-sm">
          <thead className="bg-muted/50 text-xs text-muted-foreground">
            <tr>
              <th className="px-3 py-2 text-left font-medium">{L("App::SettingsLeaveType")}</th>
              {LEAVE_COLUMNS.map((key) => (
                <th
                  key={key}
                  title={L(labelKeyOf(key))}
                  className={cn(
                    "px-3 py-2 text-center font-medium whitespace-nowrap",
                    changedSet.has(key) && "text-status-warning",
                  )}
                >
                  {L(`App::SettingsLeaveColumn:${key}`)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {leaveTypeOptions.map((leave) => (
              <tr key={leave.value} className="border-t">
                <td className="px-3 py-1.5 whitespace-nowrap">{leave.label}</td>
                {LEAVE_COLUMNS.map((key) => {
                  const selected = values[key];
                  return (
                    <td key={key} className="px-3 py-1.5 text-center">
                      <Checkbox
                        aria-label={`${leave.label} · ${L(labelKeyOf(key))}`}
                        checked={selected.includes(leave.value)}
                        onCheckedChange={(checked) =>
                          form.setFieldValue(
                            key,
                            checked === true
                              ? [...selected, leave.value]
                              : selected.filter((value) => value !== leave.value),
                          )
                        }
                      />
                    </td>
                  );
                })}
              </tr>
            ))}
            <tr className="border-t bg-muted/30 text-xs text-muted-foreground">
              <td className="px-3 py-2">{L("App::SettingsLeaveSelected")}</td>
              {LEAVE_COLUMNS.map((key) => (
                <td key={key} className="px-3 py-2 text-center whitespace-nowrap tabular-nums">
                  {values[key].length > 0
                    ? L("App::SettingsLeaveSelectedCount", values[key].length)
                    : L("App::SettingsLeaveNone")}
                </td>
              ))}
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  );

  const penaltyLadder = (section: SettingSectionMeta) => {
    const on = isPenaltyLadderOn(values);
    return (
      <div key="penaltyLadder" hidden={!blockVisible(section)}>
        {rowFrame({
          id: "penaltyLadder",
          changed: PENALTY_LADDER.flat().some((key) => changedSet.has(key)),
          label: L("App::SettingsPenaltyLadder"),
          brief: L("App::SettingsPenaltyLadderBrief"),
          detail: L("App::SettingsPenaltyLadderDetail"),
          control: (
            <StatusBadge status={on ? "success" : "neutral"}>
              {L(on ? "App::SettingsRuleOn" : "App::SettingsRuleOff")}
            </StatusBadge>
          ),
          below: (
            <div className="mt-3 overflow-x-auto rounded-md border">
              <table className="w-full text-sm">
                <thead className="bg-muted/50 text-xs text-muted-foreground">
                  <tr>
                    <th className="px-3 py-2 text-left font-medium">{L("App::SettingsPenaltyTier")}</th>
                    <th className="px-3 py-2 text-left font-medium">{L("App::SettingsPenaltyThreshold")}</th>
                    <th className="px-3 py-2 text-left font-medium">{L("App::SettingsPenaltyDays")}</th>
                  </tr>
                </thead>
                <tbody>
                  {PENALTY_LADDER.map(([threshold, days], tier) => (
                    <tr key={threshold} className="border-t align-top">
                      <td className="px-3 py-2.5 whitespace-nowrap">{L("App::SettingsPenaltyTierN", tier + 1)}</td>
                      {[
                        { key: threshold, step: "1" },
                        { key: days, step: "0.01" },
                      ].map((cell) => (
                        <td key={cell.key} className="px-3 py-1.5">
                          <form.AppField name={cell.key}>
                            {(field) => (
                              <div className="space-y-1">
                                <NumberInput
                                  field={field as unknown as SettingField<number | null>}
                                  nullable
                                  step={cell.step}
                                  label={L(labelKeyOf(cell.key))}
                                  className={cn(changedSet.has(cell.key) && "border-status-warning")}
                                />
                                <FieldError errors={fieldErrors(field.state.meta.errors)} />
                              </div>
                            )}
                          </form.AppField>
                        </td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ),
        })}
      </div>
    );
  };

  const sectionVisible = (section: SettingSectionMeta) =>
    section.rows.some((row) => rowVisible(section, row)) || blockVisible(section);
  const anyVisible = SETTING_SECTIONS.some(sectionVisible);

  return (
    <form
      className="space-y-4"
      onSubmit={(event) => {
        event.preventDefault();
        void form.handleSubmit();
      }}
    >
      <form.AppForm>
        <form.FormErrors />
      </form.AppForm>

      <div className="grid gap-6 md:grid-cols-[11rem_minmax(0,1fr)]">
        {/* 外壳顶栏 h-14 是 sticky 的，导航与分区锚点都要让出这一截，否则滚动后被它盖住 */}
        <nav aria-label={L("App::SettingsNav")} className="min-w-0 md:sticky md:top-18 md:self-start">
          <ul className="flex gap-1 overflow-x-auto md:flex-col md:overflow-visible">
            {SETTING_SECTIONS.map((section) => {
              const tally = sectionRuleTally(section, values);
              const dirty = sectionKeys(section).some((key) => changedSet.has(key));
              return (
                <li key={section.id}>
                  <button
                    type="button"
                    className="flex w-full items-center justify-between gap-3 rounded-md px-2.5 py-1.5 text-left text-sm whitespace-nowrap text-muted-foreground hover:bg-muted hover:text-foreground"
                    onClick={() =>
                      document
                        .getElementById(`settings-${section.id}`)
                        ?.scrollIntoView({ behavior: "smooth", block: "start" })
                    }
                  >
                    <span className="flex items-center gap-1.5">
                      {L(section.title)}
                      {dirty && (
                        <span
                          className="size-1.5 rounded-full bg-status-warning"
                          title={L("App::SettingsSectionDirty")}
                        />
                      )}
                    </span>
                    {tally.total > 0 && (
                      <span className="text-xs tabular-nums">
                        {tally.on}/{tally.total}
                      </span>
                    )}
                  </button>
                </li>
              );
            })}
          </ul>
        </nav>

        <div className="min-w-0 space-y-4">
          <div className="flex flex-wrap items-center gap-2">
            <div className="relative w-64 max-w-full">
              <Search
                aria-hidden
                className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground"
              />
              <Input
                type="search"
                value={search}
                onChange={(event) => setSearch(event.target.value)}
                placeholder={L("App::SettingsSearch")}
                aria-label={L("App::SettingsSearch")}
                className="pl-8"
              />
            </div>
            <Toggle variant="outline" pressed={onlyOn} onPressedChange={setOnlyOn}>
              {L("App::SettingsOnlyEnabled")}
            </Toggle>
          </div>

          {!anyVisible && (
            <div className="rounded-lg border bg-card p-8 text-center text-sm text-muted-foreground">
              {L("App::SettingsNoMatch")}
            </div>
          )}

          {SETTING_SECTIONS.map((section) => (
            <section
              key={section.id}
              id={`settings-${section.id}`}
              hidden={!sectionVisible(section)}
              className="scroll-mt-18 overflow-hidden rounded-lg border bg-card"
            >
              <header className="flex flex-wrap items-center gap-x-3 gap-y-1 border-b px-4 py-3">
                <h2 className="text-sm font-semibold">{L(section.title)}</h2>
                {section.effect && <EffectBadge effect={section.effect} />}
                {section.description && (
                  <p className="basis-full text-xs text-muted-foreground">{L(section.description)}</p>
                )}
              </header>
              <div className="divide-y">
                {section.block === "penaltyLadder" && penaltyLadder(section)}
                {section.rows.map((row) => renderRow(section, row))}
                {section.block === "leaveMatrix" && leaveMatrix(section)}
              </div>
            </section>
          ))}

          <PermissionGuard policy={AttendancePermissions.Settings.Update}>
            <div className="sticky bottom-4 z-10 flex flex-wrap items-center justify-between gap-3 rounded-lg border bg-card px-4 py-3 shadow-sm">
              <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
                {changed.length > 0 ? (
                  <>
                    <span className="font-medium text-foreground">
                      {L("App::SettingsUnsavedCount", changed.length)}
                    </span>
                    {effects.map((effect) => (
                      <EffectBadge key={effect} effect={effect} />
                    ))}
                  </>
                ) : (
                  L("App::SettingsNoChanges")
                )}
              </div>
              <div className="flex gap-2">
                <Button
                  type="button"
                  variant="outline"
                  disabled={changed.length === 0}
                  onClick={() => form.reset(saved)}
                >
                  {L("App::SettingsDiscard")}
                </Button>
                <form.AppForm>
                  <SubmitButton>{L("App::Save")}</SubmitButton>
                </form.AppForm>
              </div>
            </div>
          </PermissionGuard>
        </div>
      </div>
    </form>
  );
}
