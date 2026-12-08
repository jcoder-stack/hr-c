import { type Localize, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { FileSpreadsheet, Upload, X } from "lucide-react";
import { useMemo, useRef, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getApiAttendanceBulkImportsActive,
  getGetApiAttendanceBulkImportsActiveQueryKey,
  getPostApiAttendanceBulkImportsMutationOptions,
  usePostApiAttendanceBulkImports,
} from "@/api/endpoints/bulk-import/bulk-import";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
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
import { Field, FieldDescription, FieldError, FieldLabel } from "@/components/ui/field";
import { cn } from "cn";
import {
  bulkMutationErrorAction,
  defaultBulkMonth,
  existingTaskId,
  prefilterFiles,
  uploadProblemKey,
} from "./-bulk-imports";
import { ImportGuideList } from "./-import-guide-view";
import { monthOptions } from "./-imports";

interface BulkImportFormValues {
  files: File[];
  month: string;
}

function createBulkImportSchema(L: Localize) {
  return z
    .object({
      files: z.array(z.instanceof(File)),
      month: z.string(),
    })
    .superRefine((v, ctx) => {
      // 与对话框里的清单同一套判断：标红的文件在，提交就报错，不灰显按钮
      const key = uploadProblemKey(prefilterFiles(v.files));
      if (key) ctx.addIssue({ code: "custom", path: ["files"], message: L(key) });
    });
}

function formatFileSize(bytes: number): string {
  return bytes >= 1024 * 1024
    ? `${(bytes / 1024 / 1024).toFixed(1)} MB`
    : `${Math.max(1, Math.round(bytes / 1024))} KB`;
}

function DropZone(props: { onAdd: (files: File[]) => void; invalid: boolean }) {
  const L = useLocalization();
  const inputRef = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);
  return (
    <div
      className={cn(
        "flex flex-col items-center gap-2 rounded-lg border border-dashed border-border px-4 py-6 text-sm text-muted-foreground",
        dragging && "bg-muted",
        props.invalid && "border-destructive",
      )}
      onDragOver={(event) => {
        event.preventDefault();
        setDragging(true);
      }}
      onDragLeave={() => setDragging(false)}
      onDrop={(event) => {
        event.preventDefault();
        setDragging(false);
        props.onAdd(Array.from(event.dataTransfer.files));
      }}
    >
      <Upload width={16} height={16} />
      <span>{L("App::BulkImport:DropHere")}</span>
      <Button type="button" variant="outline" size="sm" onClick={() => inputRef.current?.click()}>
        {L("App::BulkImport:ChooseFiles")}
      </Button>
      <input
        ref={inputRef}
        type="file"
        multiple
        accept=".xlsx,.xls"
        className="sr-only"
        tabIndex={-1}
        onChange={(event) => {
          props.onAdd(Array.from(event.target.files ?? []));
          // 清空后同一个文件被移除再选也能触发 change
          event.target.value = "";
        }}
      />
    </div>
  );
}

function FileList(props: { files: File[]; onRemove: (file: File) => void }) {
  const L = useLocalization();
  const p = prefilterFiles(props.files);
  const rejected = new Map(p.rejected.map((r) => [r.file, r.reason]));
  const shown = props.files.filter((f) => !f.name.startsWith("~$"));
  return (
    <div className="space-y-2">
      {shown.length > 0 && (
        <ul className="divide-y divide-border rounded-lg border border-border text-sm">
          {shown.map((file, index) => {
            const reason = rejected.get(file);
            return (
              <li key={`${file.name}-${index}`} className="flex items-center gap-2 px-3 py-1.5">
                <FileSpreadsheet width={14} height={14} className="shrink-0 text-muted-foreground" />
                <span className="min-w-0 flex-1 truncate">{file.name}</span>
                {reason ? (
                  <span className="shrink-0 text-destructive">
                    {L(`App::BulkImport:Rejected:${reason}`)}
                  </span>
                ) : null}
                <span className="shrink-0 tabular-nums text-muted-foreground">
                  {formatFileSize(file.size)}
                </span>
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  aria-label={L("App::BulkImport:Exclude")}
                  onClick={() => props.onRemove(file)}
                >
                  <X width={14} height={14} />
                </Button>
              </li>
            );
          })}
        </ul>
      )}
      {p.ignoredLockFiles > 0 && (
        <p className="text-sm text-muted-foreground">
          {L("App::BulkImport:IgnoredLockFiles", p.ignoredLockFiles)}
        </p>
      )}
      {p.totalTooLarge && <p className="text-sm text-destructive">{L("App::BulkImport:TotalTooLarge")}</p>}
      {p.tooMany && <p className="text-sm text-destructive">{L("App::BulkImport:TooMany")}</p>}
    </div>
  );
}

const createKey = getPostApiAttendanceBulkImportsMutationOptions().mutationKey;

/** 拒绝里没带任务 Id 时，向后端要当前进行中的那个。 */
async function activeTaskId(): Promise<string | null> {
  try {
    return (await getApiAttendanceBulkImportsActive())?.id ?? null;
  } catch {
    return null;
  }
}

export interface BulkImportDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** 从周期工作台打开时带上本周期的月份（月首日 yyyy-MM-01），所属月份锁定不让改。 */
  month?: string;
}

export function BulkImportDialog(props: BulkImportDialogProps) {
  const L = useLocalization();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const timeZone = useTenantTimeZone();
  const { mutateAsync } = usePostApiAttendanceBulkImports();
  const openTask = (id: string) => navigate({ to: "/imports/bulk/$id", params: { id } });
  // 候选范围与默认月份以「打开对话框那天」为界，不是模块加载那一刻。
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const today = useMemo(() => todayIso(timeZone, new Date()), [props.open, timeZone]);
  const monthOptionsList = useMemo(() => monthOptions(today, 18), [today]);

  const form = useAppForm(
    abpFormOptions<BulkImportFormValues>({
      defaultValues: { files: [], month: props.month ?? defaultBulkMonth(today) },
      schema: createBulkImportSchema(L),
      submit: async (value) => {
        // 上一次提交还在途就丢弃：连点上传只发一个请求
        if (queryClient.isMutating({ mutationKey: createKey }) > 0) return;
        const { accepted } = prefilterFiles(value.files);
        try {
          const task = await mutateAsync({
            data: {
              Files: accepted,
              Month: value.month,
            },
          });
          await queryClient.invalidateQueries({
            queryKey: getGetApiAttendanceBulkImportsActiveQueryKey(),
          });
          // 生成类型把 id 标成可选，后端一定返回；真没有就当失败报出来，不能悄悄关掉对话框
          if (!task.id) throw new Error("bulk import id missing");
          props.onOpenChange(false);
          await openTask(task.id);
        } catch (error) {
          if (bulkMutationErrorAction(error) === "openExisting") {
            const existingId = existingTaskId(error) ?? (await activeTaskId());
            if (existingId) {
              await queryClient.invalidateQueries({
                queryKey: getGetApiAttendanceBulkImportsActiveQueryKey(),
              });
              toast.info(L("App::BulkImport:OpenedExisting"));
              props.onOpenChange(false);
              await openTask(existingId);
              return;
            }
          }
          // 超限这类拒绝是整次请求级的，没有字段可挂
          showError(error);
        }
      },
    }),
  );

  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::BulkImport")}</DialogTitle>
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void form.handleSubmit();
          }}
        >
          <OptionalMarks>
            <form.AppField name="files">
              {(field) => (
                <Field data-invalid={field.state.meta.errors.length > 0 || undefined}>
                  <DropZone
                    invalid={field.state.meta.errors.length > 0}
                    onAdd={(added) => field.handleChange([...field.state.value, ...added])}
                  />
                  <FileList
                    files={field.state.value}
                    onRemove={(file) =>
                      field.handleChange(field.state.value.filter((f) => f !== file))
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
            <ImportGuideList />

            {props.month ? (
              <Field>
                <FieldLabel>{L("App::ImportMonth")}</FieldLabel>
                <p className="text-sm">{props.month.slice(0, 7)}</p>
                <FieldDescription>{L("App::BulkImport:MonthLockedHint")}</FieldDescription>
              </Field>
            ) : (
              <form.AppField name="month">
                {(field) => (
                  <field.SelectField
                    label={L("App::ImportMonth")}
                    description={L("App::BulkImport:MonthHint")}
                    options={monthOptionsList}
                  />
                )}
              </form.AppField>
            )}
          </OptionalMarks>

          <DialogFooter>
            <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
              {L("Form:Cancel")}
            </Button>
            <form.AppForm>
              <form.Subscribe selector={(state) => state.isSubmitting}>
                {(isSubmitting) => (
                  <SubmitButton pending={isSubmitting}>
                    {L("App::BulkImport:UploadAndPreview")}
                  </SubmitButton>
                )}
              </form.Subscribe>
            </form.AppForm>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
