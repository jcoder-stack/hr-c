import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useMemo } from "react";
import { z } from "zod";
import {
  getGetApiAttendanceImportsQueryKey,
  usePostApiAttendanceImports,
} from "@/api/endpoints/import/import";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { OptionalMarks, useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Field, FieldError, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import type { JcStackAttendanceImportImportBatchDto } from "@/api/models";
import {
  acceptedFiles,
  allowsMultipleFiles,
  IMPORT_KIND,
  IMPORT_KIND_KEYS,
  monthOptions,
  needsMonth,
  toImportKind,
  UPLOAD_KINDS,
  validateImportMonth,
} from "@/routes/_layout/_authed/imports/-imports";
import { ImportKindGuide } from "@/routes/_layout/_authed/imports/-import-guide-view";
import { refreshOvertimeMachine } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { OvertimeMachineImportPanel } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-import";
import { scheduleRecalculationNotice } from "@/routes/_layout/_authed/imports/-import-guide";
import { toast } from "sonner";

interface ImportFormValues {
  kind: string;
  dryRun: boolean;
  files: File[];
  month: string;
}

const EMPTY_VALUES: ImportFormValues = {
  kind: "",
  dryRun: false,
  files: [],
  month: "",
};

/** 本仓库唯一一份不以 `src/api/schemas/` 的生成 schema 为基底的表单：上传 body 的 `File`
 *  字段没有可扩展的生成 schema（multipart 在生成侧只是 `Blob`），只能整份手写。 */
function createImportSchema(L: Localize) {
  return z
    .object({
      kind: z.string().min(1, L("Form:Required")),
      dryRun: z.boolean(),
      files: z.array(z.instanceof(File)).min(1, L("Form:Required")),
      month: z.string(),
    })
    .superRefine((v, ctx) => {
      if (!validateImportMonth(v.kind, v.month)) {
        ctx.addIssue({
          code: "custom",
          path: ["month"],
          message: L("Form:Required"),
        });
      }
    });
}

export interface ImportDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** 从别的页面打开时带好种类与月份（月首日 yyyy-MM-01）；带了种类就不让改。 */
  preset?: { kind: number; month?: string };
  /** 给了就不跳到批次详情，导完交回调用方（如对账页刷新结果）。 */
  onImported?: (batches: JcStackAttendanceImportImportBatchDto[]) => void;
}

export function ImportDialog(props: ImportDialogProps) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const { mutateAsync } = usePostApiAttendanceImports();
  const kindOptions = useMemo(
    () =>
      UPLOAD_KINDS.map((k) => ({
        value: String(k),
        label: L(IMPORT_KIND_KEYS[k]),
      })),
    [L],
  );
  // 候选范围以「打开对话框那天」为界，而不是模块加载那一刻——对话框可能在页面打开很久之后才第一次弹出。
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const monthOptionsList = useMemo(() => {
    const options = monthOptions(todayIso(timeZone), 18);
    const preset = props.preset?.month;
    // 带来的月份可能早于候选范围（翻看很早的周期），补进去，否则下拉框显示空白
    return preset && !options.some((o) => o.value === preset)
      ? [...options, { value: preset, label: preset.slice(0, 7) }]
      : options;
  }, [props.open, timeZone, props.preset?.month]);
  const preset = props.preset;
  const defaultValues = useMemo<ImportFormValues>(
    () =>
      preset
        ? {
            ...EMPTY_VALUES,
            kind: String(preset.kind),
            month: preset.month ?? "",
          }
        : EMPTY_VALUES,
    [preset],
  );

  const form = useAppForm(
    abpFormOptions<ImportFormValues>({
      defaultValues,
      schema: createImportSchema(L),
      submit: async (value) => {
        // schema 已挡住空文件与空种类，这两行只为把类型收窄。
        const kind = toImportKind(value.kind);
        if (value.files.length === 0 || kind === undefined) return;
        const batches: JcStackAttendanceImportImportBatchDto[] = [];
        // 多份文件逐份导、各成一个批次；一份被拒不挡后面几份
        const files = allowsMultipleFiles(value.kind) ? value.files : value.files.slice(0, 1);
        for (const file of files) {
          try {
            const batch = await mutateAsync({
              data: {
                Kind: kind,
                DryRun: value.dryRun,
                File: file,
                ...(needsMonth(value.kind) ? { Month: value.month } : {}),
              },
            });
            batches.push(batch);
            const notice = scheduleRecalculationNotice(batch);
            if (notice) toast[notice.tone](L(notice.key, String(notice.count ?? "")));
          } catch (error) {
            // 后端的拒绝理由是整份文件级的（表头对不上、不是企微导出、超出代理体积上限），
            // 没有对应的表单字段可挂，只能走 toast。
            showError(error);
          }
        }
        await queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceImportsQueryKey(),
        });
        if (kind === IMPORT_KIND.OvertimeMachine) await refreshOvertimeMachine(queryClient);
        if (batches.length === 0) return;
        props.onOpenChange(false);
        if (props.onImported) {
          props.onImported(batches);
          return;
        }
        const only = batches.length === 1 ? batches[0]?.id : undefined;
        if (only) await navigate({ to: "/imports/$id", params: { id: only } });
      },
    }),
  );

  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::ImportUpload")}</DialogTitle>
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void form.handleSubmit();
          }}
        >
          <OptionalMarks>
            <form.AppField name="kind">
              {(field) => (
                <field.SelectField
                  label={L("App::ImportKind")}
                  required
                  options={kindOptions}
                  disabled={preset !== undefined}
                />
              )}
            </form.AppField>

            <form.Subscribe selector={(state) => state.values.kind}>
              {(kind) =>
                needsMonth(kind) ? (
                  <form.AppField name="month">
                    {(field) => (
                      <field.SelectField
                        label={L("App::ImportMonth")}
                        required
                        options={monthOptionsList}
                      />
                    )}
                  </form.AppField>
                ) : null
              }
            </form.Subscribe>

            <form.Subscribe selector={(state) => state.values.kind}>
              {(kind) => <ImportKindGuide kind={kind} />}
            </form.Subscribe>

            <form.Subscribe selector={(state) => state.values.kind}>
              {(kind) =>
                String(kind) === String(IMPORT_KIND.OvertimeMachine) ? null : (
                  <>
                {/* 没有 FileField 字段组件，为一处用法新造一个不划算，直接用原生 file 输入拼 Field 外壳。 */}
                <form.Subscribe selector={(state) => state.values.kind}>
                  {(kind) => (
                    <form.AppField name="files">
                      {(field) => (
                        <Field
                          data-invalid={
                            field.state.meta.errors.length > 0 || undefined
                          }
                        >
                          <FieldLabel htmlFor={field.name}>
                            {L("App::ImportFile")}
                          </FieldLabel>
                          <Input
                            id={field.name}
                            name={field.name}
                            type="file"
                            accept={acceptedFiles(kind)}
                            multiple={allowsMultipleFiles(kind)}
                            aria-required
                            aria-invalid={
                              field.state.meta.errors.length > 0 || undefined
                            }
                            onBlur={field.handleBlur}
                            onChange={(event) =>
                              field.handleChange(
                                Array.from(event.target.files ?? []),
                              )
                            }
                          />
                          <FieldError
                            errors={field.state.meta.errors.map((error) =>
                              typeof error === "string"
                                ? { message: error }
                                : (error as { message?: string } | undefined),
                            )}
                          />
                        </Field>
                      )}
                    </form.AppField>
                  )}
                </form.Subscribe>

                <div className="space-y-2">
                  <form.AppField name="dryRun">
                    {(field) => (
                      <field.SwitchField label={L("App::ImportDryRun")} />
                    )}
                  </form.AppField>
                  <p className="text-sm text-muted-foreground">
                    {L("App::ImportDryRunHint")}
                  </p>
                </div>
                  </>
                )
              }
            </form.Subscribe>
          </OptionalMarks>

          <form.Subscribe selector={(state) => state.values.kind}>
            {(kind) =>
              // 弹性时长卡与弹性时长页同一套「预览 → 确认」，不走试运行开关
              String(kind) === String(IMPORT_KIND.OvertimeMachine) ? (
                <OvertimeMachineImportPanel onClose={() => props.onOpenChange(false)} />
              ) : (
                <DialogFooter>
                  <Button
                    type="button"
                    variant="ghost"
                    onClick={() => props.onOpenChange(false)}
                  >
                    {L("Form:Cancel")}
                  </Button>
                  <form.AppForm>
                    <form.Subscribe selector={(state) => state.isSubmitting}>
                      {(isSubmitting) => (
                        <SubmitButton pending={isSubmitting}>
                          {L("App::ImportUpload")}
                        </SubmitButton>
                      )}
                    </form.Subscribe>
                  </form.AppForm>
                </DialogFooter>
              )
            }
          </form.Subscribe>
        </form>
      </DialogContent>
    </Dialog>
  );
}
