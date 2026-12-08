import { type Localize, PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useEffect, useRef, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import { usePostApiAttendancePeriodsCodeRecalculate } from "@/api/endpoints/period/period";
import {
  useGetApiAttendanceRecalculationRunsId,
  usePostApiAttendanceRecalculationRunsIdAbandon,
} from "@/api/endpoints/recalculation/recalculation";
import { postApiAttendanceRecalculationRunsIdAbandonBodyReasonMax } from "@/api/schemas/recalculation/recalculation";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { loadEmployeeOptions } from "@/components/attendance/lookups";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
import {
  Accordion,
  AccordionContent,
  AccordionItem,
  AccordionTrigger,
} from "@/components/ui/accordion";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import { ReasonDialog } from "@/routes/_layout/_authed/periods/$code/-reason-dialog";
import { displayUser } from "@/routes/_layout/_authed/periods/-display-user";
import {
  RUN_STATUS_KEYS,
  RUN_STATUS_TONE,
  shouldKeepPolling,
} from "@/routes/_layout/_authed/periods/-workbench";

const RECALCULATE_SCOPE = { All: "all", Employees: "employees" } as const;

interface RecalculateFormValues {
  scope: (typeof RECALCULATE_SCOPE)[keyof typeof RECALCULATE_SCOPE];
  employeeIds: string[];
}

/** 范围与员工放进同一个 schema：只有选「指定员工」时员工才必填，两者分开校验会让
 *  切回「全周期」后残留的错误提示挡住提交。 */
function createRecalculateSchema(L: Localize) {
  return z
    .object({
      scope: z.enum([RECALCULATE_SCOPE.All, RECALCULATE_SCOPE.Employees]),
      employeeIds: z.array(z.string()),
    })
    .superRefine((value, ctx) => {
      if (value.scope === RECALCULATE_SCOPE.Employees && value.employeeIds.length === 0) {
        ctx.addIssue({
          code: "custom",
          path: ["employeeIds"],
          message: L("App::WorkbenchRecalculateEmployeeRequired"),
        });
      }
    });
}

export interface RecalculateDialogProps {
  code: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onStarted: (runId: string) => void | Promise<void>;
}

export function RecalculateDialog(props: RecalculateDialogProps) {
  const L = useLocalization();
  const recalculate = usePostApiAttendancePeriodsCodeRecalculate();

  const form = useAppForm(
    abpFormOptions<RecalculateFormValues>({
      defaultValues: { scope: RECALCULATE_SCOPE.All, employeeIds: [] },
      schema: createRecalculateSchema(L),
      submit: async (value) => {
        const run = await recalculate.mutateAsync({
          code: props.code,
          data:
            value.scope === RECALCULATE_SCOPE.Employees
              ? { employeeIds: value.employeeIds }
              : { employeeIds: null },
        });
        if (run.id) await props.onStarted(run.id);
        props.onOpenChange(false);
      },
    }),
  );

  return (
    <Dialog
      open={props.open}
      onOpenChange={(open) => {
        if (!open) {
          form.reset();
          props.onOpenChange(false);
        }
      }}
    >
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::WorkbenchRecalculate")}</DialogTitle>
        </DialogHeader>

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

          <form.AppField name="scope">
            {(field) => (
              <div className="space-y-2">
                <Label>{L("App::WorkbenchRecalculateScope")}</Label>
                <ToggleGroup
                  type="single"
                  variant="outline"
                  value={field.state.value}
                  onValueChange={(value) => {
                    // Radix 在再次点击已选项时给空串；范围必须二选一，空值忽略。
                    if (value) field.handleChange(value as RecalculateFormValues["scope"]);
                  }}
                >
                  <ToggleGroupItem value={RECALCULATE_SCOPE.All}>
                    {L("App::WorkbenchRecalculateScopeAll")}
                  </ToggleGroupItem>
                  <ToggleGroupItem value={RECALCULATE_SCOPE.Employees}>
                    {L("App::WorkbenchRecalculateScopeEmployees")}
                  </ToggleGroupItem>
                </ToggleGroup>
              </div>
            )}
          </form.AppField>

          <form.Subscribe selector={(state) => state.values.scope}>
            {(scope) =>
              scope === RECALCULATE_SCOPE.Employees ? (
                <form.AppField name="employeeIds">
                  {(field) => (
                    <field.MultiComboboxField
                      label={L("App::WorkbenchRecalculateEmployees")}
                      required
                      loadOptions={loadEmployeeOptions}
                    />
                  )}
                </form.AppField>
              ) : null
            }
          </form.Subscribe>

          <DialogFooter>
            <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
              {L("Form:Cancel")}
            </Button>
            <form.AppForm>
              <SubmitButton pending={recalculate.isPending}>
                {L("App::WorkbenchRecalculate")}
              </SubmitButton>
            </form.AppForm>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

interface AbandonDialogProps {
  runId: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onDone: () => void | Promise<void>;
}

function AbandonDialog(props: AbandonDialogProps) {
  const L = useLocalization();
  const abandon = usePostApiAttendanceRecalculationRunsIdAbandon();

  return (
    <ReasonDialog
      open={props.open}
      onOpenChange={props.onOpenChange}
      title={L("App::WorkbenchAbandon")}
      fieldId="abandon-reason"
      label={L("App::WorkbenchAbandonReason")}
      requiredMessage={L("App::WorkbenchAbandonReasonRequired")}
      maxLength={postApiAttendanceRecalculationRunsIdAbandonBodyReasonMax}
      confirmLabel={L("App::WorkbenchAbandon")}
      submit={async (reason) => {
        await abandon.mutateAsync({ id: props.runId, data: { reason } });
        await props.onDone();
      }}
    />
  );
}

export interface RecalculationProgressProps {
  runId: string;
  /** 终态或放弃后刷新工作台：最近重算那一格的计数来自周期 DTO，不会跟着轮询自己更新。 */
  onSettled: () => void | Promise<void>;
}

export function RecalculationProgress(props: RecalculationProgressProps) {
  const L = useLocalization();
  const [abandoning, setAbandoning] = useState(false);

  const query = useGetApiAttendanceRecalculationRunsId(props.runId, {
    query: {
      // 返回 false 即停止轮询：落到终态后不再打请求；查询报错时 data 仍是 undefined，
      // 不单独判 error 就会被当成「还没拿到状态」而每 2 秒重试到底。
      refetchInterval: (runQuery) =>
        runQuery.state.status === "error"
          ? false
          : shouldKeepPolling(runQuery.state.data?.status)
            ? 2000
            : false,
    },
  });
  const run = query.data;
  const status = run?.status ?? 0;
  const settledRunId = useRef<string | null>(null);

  // 轮询自身不会更新工作台的「最近重算」那一格——它来自周期 DTO。
  // 每个 run 只在首次落到终态时刷新一次，否则刷新引发的重渲染会把自己再触发一遍。
  useEffect(() => {
    if (run === undefined || shouldKeepPolling(run.status)) return;
    if (settledRunId.current === props.runId) return;
    settledRunId.current = props.runId;
    void props.onSettled();
  }, [run, props.runId, props.onSettled]);

  if (query.isError) return <FormErrorSummary errors={[L("Crud:OperationFailed")]} />;
  if (!run) return null;

  const statusKey = RUN_STATUS_KEYS[status];
  const total = run.totalDays ?? 0;
  const done = (run.succeeded ?? 0) + (run.failed ?? 0) + (run.skipped ?? 0);
  const percent = total > 0 ? Math.min(100, Math.round((done / total) * 100)) : 0;
  const failedItems = run.failedItems ?? [];
  const running = shouldKeepPolling(status);

  return (
    <Card className="gap-3 py-4">
      <CardHeader className="flex flex-wrap items-center justify-between gap-2 px-4">
        <CardDescription className="flex items-center gap-2">
          {L("App::WorkbenchRunProgress")}
          <StatusBadge status={RUN_STATUS_TONE[status] ?? "neutral"}>
            {statusKey ? L(statusKey) : status}
          </StatusBadge>
        </CardDescription>
        {running ? (
          <PermissionGuard policy={AttendancePermissions.Calculation.Recalculate}>
            <Button variant="outline" size="sm" onClick={() => setAbandoning(true)}>
              {L("App::WorkbenchAbandon")}
            </Button>
          </PermissionGuard>
        ) : null}
      </CardHeader>

      <CardContent className="space-y-3 px-4">
        <div className="h-2 w-full overflow-hidden rounded-full bg-muted">
          <div className="h-full bg-primary transition-[width]" style={{ width: `${percent}%` }} />
        </div>
        <p className="text-sm tabular-nums text-muted-foreground">
          {L(
            "App::WorkbenchRunCounts",
            run.succeeded ?? 0,
            run.failed ?? 0,
            run.skipped ?? 0,
            total,
          )}
        </p>
        {run.abandonReason ? (
          <p className="text-sm text-muted-foreground">
            {L("App::WorkbenchAbandonReason")}: {run.abandonReason}
          </p>
        ) : null}

        {failedItems.length > 0 ? (
          <Accordion type="single" collapsible>
            <AccordionItem value="failed">
              <AccordionTrigger>
                {L("App::WorkbenchRunFailedItems", failedItems.length)}
              </AccordionTrigger>
              <AccordionContent>
                <ul className="space-y-1 text-sm">
                  {failedItems.map((item) => (
                    <li
                      key={`${item.employeeId}-${item.date}`}
                      className="flex flex-wrap gap-2 border-b border-border pb-1 last:border-b-0"
                    >
                      <span className="tabular-nums">{item.date}</span>
                      <span>{displayUser(item.employeeName, item.employeeId)}</span>
                      <span className="text-muted-foreground">
                        {item.message || item.errorCode || "—"}
                      </span>
                    </li>
                  ))}
                </ul>
              </AccordionContent>
            </AccordionItem>
          </Accordion>
        ) : null}
      </CardContent>

      <AbandonDialog
        runId={props.runId}
        open={abandoning}
        onOpenChange={setAbandoning}
        onDone={async () => {
          // 只 refetch：刷出来的终态会触发上面的终态副作用，工作台由它刷新一次就够。
          await query.refetch();
          toast.success(L("App::WorkbenchAbandonDone"));
        }}
      />
    </Card>
  );
}
