import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useStore } from "@tanstack/react-form";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getApiAttendanceWecomSyncApprovalControls,
  getGetApiAttendanceWecomSyncSettingsQueryKey,
  putApiAttendanceWecomSyncSettings,
  useGetApiAttendanceWecomSyncSettings,
  usePostApiAttendanceWecomSyncTestConnection,
} from "@/api/endpoints/we-com-sync/we-com-sync";
import type {
  JcStackAttendanceSyncWeComApprovalControlsDto,
  JcStackAttendanceSyncWeComSyncSettingsDto,
} from "@/api/models";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { useAppForm } from "@/components/form/form-hook";
import { FormSection } from "@/components/form/form-section";
import { SubmitButton } from "@/components/form/submit-button";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Field, FieldDescription } from "@/components/ui/field";
import { Skeleton } from "@/components/ui/skeleton";
import {
  APPROVAL_FIELDS,
  APPROVAL_KINDS,
  type ApprovalFieldKey,
  type ApprovalKind,
  controlOptions,
} from "@/routes/_layout/_authed/settings/-approval-fields";
import {
  createWeComSyncSchema,
  toInput,
  toValues,
  type WeComSyncFormValues,
} from "@/routes/_layout/_authed/settings/-wecom-sync-form";

const KIND_TITLE_KEYS: Record<ApprovalKind, string> = {
  leave: "App::ApprovalKindLeave",
  outing: "App::ApprovalKindOuting",
  trip: "App::ApprovalKindTrip",
  makeup: "App::ApprovalKindMakeup",
};

/** 「设置」页的企微同步页签：单独取数、单独保存，调用方负责按 `Attendance.Sync.Configure` 决定是否挂载。 */
export function WeComSyncSection() {
  const L = useLocalization();
  const query = useGetApiAttendanceWecomSyncSettings();

  if (query.isError) return <FormErrorSummary errors={[L("Crud:OperationFailed")]} />;
  if (!query.data) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>{L("App::WeComSyncSection")}</CardTitle>
        </CardHeader>
        <CardContent className="space-y-4">
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
          <Skeleton className="h-8 w-full" />
        </CardContent>
      </Card>
    );
  }
  return <WeComSyncForm settings={query.data} />;
}

/** 拿到后端设置才挂载：defaultValues 只在首渲时读取，之后数据变化不会重置表单。 */
function WeComSyncForm({ settings }: { settings: JcStackAttendanceSyncWeComSyncSettingsDto }) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const test = usePostApiAttendanceWecomSyncTestConnection({ mutation: { onError: showError } });
  const result = test.data;
  const [controls, setControls] = useState<JcStackAttendanceSyncWeComApprovalControlsDto>();
  const readControls = useMutation({
    mutationFn: () => getApiAttendanceWecomSyncApprovalControls(),
    onSuccess: (data) => {
      setControls(data);
      toast.success(L("App::ApprovalFieldsReadDone"));
    },
    onError: showError,
  });
  const [secretConfigured, setSecretConfigured] = useState(settings.appSecretConfigured ?? false);

  const form = useAppForm(
    abpFormOptions({
      defaultValues: toValues(settings),
      schema: createWeComSyncSchema(L),
      submit: async (value: WeComSyncFormValues) => {
        await putApiAttendanceWecomSyncSettings(toInput(value));
        test.reset();
        if (value.appSecret.trim() !== "") setSecretConfigured(true);
        form.reset({ ...value, appSecret: "" });
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceWecomSyncSettingsQueryKey(),
        });
      },
      onSuccess: () => toast.success(L("Crud:Saved")),
    }),
  );

  const savedFields = useStore(form.store, (state) => state.values.approvalFields);
  const optionsByField = useMemo(
    () =>
      Object.fromEntries(
        APPROVAL_FIELDS.map(({ key, kind }) => [
          key,
          controlOptions(controls?.[kind], savedFields[key], L),
        ]),
      ) as Record<ApprovalFieldKey, ReturnType<typeof controlOptions>>,
    [controls, savedFields, L],
  );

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

      <div className="divide-y rounded-lg border bg-card">
        <FormSection title={L("App::WeComSyncSection")} description={L("App::WeComSyncSectionDesc")}>
          <form.AppField name="corpId">
            {(field) => <field.TextField label={L("App::WeComSyncCorpId")} autoComplete="off" />}
          </form.AppField>
          <form.AppField name="appSecret">
            {(field) => (
              <field.TextField
                label={L("App::WeComSyncSecret")}
                type="password"
                autoComplete="new-password"
                placeholder={secretConfigured ? L("App::WeComSyncSecretConfigured") : undefined}
              />
            )}
          </form.AppField>
          <form.AppField name="syncFrom">
            {(field) => (
              <field.DateField
                label={L("App::WeComSyncFrom")}
                description={L("App::WeComSyncFromDesc")}
              />
            )}
          </form.AppField>
          <form.AppField name="approvalMonthsAround">
            {(field) => (
              <field.NumberField
                label={L("App::WeComSyncApprovalMonths")}
                description={L("App::WeComSyncApprovalMonthsDesc")}
                required
              />
            )}
          </form.AppField>
          <form.AppField name="autoSyncTimes">
            {(field) => (
              <field.TextField
                label={L("App::WeComSyncAutoTimes")}
                description={L("App::WeComSyncAutoTimesDesc")}
                placeholder="HH:mm, HH:mm"
                autoComplete="off"
              />
            )}
          </form.AppField>
          <Field>
            <div className="flex flex-wrap items-center gap-3">
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={test.isPending}
                onClick={() => test.mutate()}
              >
                {test.isPending && <Loader2 width={14} height={14} className="animate-spin" />}
                {L("App::WeComSyncTest")}
              </Button>
              {!test.isPending && result?.success === true && (
                <span className="text-sm text-status-success">
                  {L("App::WeComSyncTestOk", String(result.memberCount ?? 0))}
                </span>
              )}
              {!test.isPending && result?.success === false && (
                <span className="text-sm text-status-error">
                  {result.error || L("Crud:OperationFailed")}
                </span>
              )}
            </div>
            <form.Subscribe selector={(state) => state.isDirty}>
              {(isDirty) => (
                <FieldDescription>
                  {L(isDirty ? "App::WeComSyncTestDirtyHint" : "App::WeComSyncTestHint")}
                </FieldDescription>
              )}
            </form.Subscribe>
          </Field>
          <p className="text-xs leading-relaxed text-muted-foreground">
            {L("App::WeComSyncIpHint")}
          </p>
        </FormSection>

        <FormSection
          title={L("App::ApprovalFieldsSection")}
          description={L("App::ApprovalFieldsSectionDesc")}
        >
          <Field>
            <div className="flex flex-wrap items-center gap-3">
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={readControls.isPending}
                onClick={() => readControls.mutate()}
              >
                {readControls.isPending && (
                  <Loader2 width={14} height={14} className="animate-spin" />
                )}
                {L("App::ApprovalFieldsRead")}
              </Button>
            </div>
            <FieldDescription>{L("App::ApprovalFieldsReadHint")}</FieldDescription>
          </Field>
          {APPROVAL_KINDS.map((kind) => (
            <div key={kind} className="space-y-4">
              <h4 className="text-sm font-medium">{L(KIND_TITLE_KEYS[kind])}</h4>
              {controls?.[kind]?.noRecentApprovals === true && (
                <p className="text-xs leading-relaxed text-muted-foreground">
                  {L("App::ApprovalFieldsNoRecent")}
                </p>
              )}
              {APPROVAL_FIELDS.filter((def) => def.kind === kind).map((def) => (
                <form.AppField key={def.key} name={`approvalFields.${def.key}`}>
                  {(field) => (
                    <field.MultiComboboxField
                      label={L(def.labelKey)}
                      options={optionsByField[def.key]}
                      placeholder={L("App::ApprovalFieldSelectPlaceholder")}
                    />
                  )}
                </form.AppField>
              ))}
            </div>
          ))}
        </FormSection>

        <div className="flex items-center justify-end gap-2 px-6 py-4">
          <form.Subscribe selector={(state) => state.isSubmitting}>
            {(isSubmitting) => <SubmitButton pending={isSubmitting} />}
          </form.Subscribe>
        </div>
      </div>
    </form>
  );
}
