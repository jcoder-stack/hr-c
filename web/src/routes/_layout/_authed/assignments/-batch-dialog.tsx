import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Loader2 } from "lucide-react";
import { Fragment, useState } from "react";
import { postApiAttendanceAssignmentsBatchPreview } from "@/api/endpoints/employee-assignment/employee-assignment";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { type LookupOption, loadEmployeeOptions } from "@/components/attendance/lookups";
import { formatPeriod } from "@/components/attendance/time";
import { OptionalMarks, useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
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
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import {
  assignmentAnchorVisibility,
  type BatchFormValues,
  createBatchSchema,
  toBatchInput,
} from "@/routes/_layout/_authed/assignments/-assignment-form";
import {
  type BatchChange,
  type BatchPlan,
  batchPlanCounts,
  batchPlanGroups,
  batchPlanRejected,
} from "@/routes/_layout/_authed/assignments/-batch-plan";

/** 计划里的一行：谁、哪个部门、进哪个组、什么区间。 */
function BatchChangeRow(props: { change: BatchChange }) {
  const L = useLocalization();
  const { change } = props;
  return (
    <li className="space-y-0.5 border-border border-b py-2 text-sm last:border-b-0">
      <div className="flex flex-wrap items-center gap-2">
        <span>{change.employeeName || change.employeeNo || ""}</span>
        {change.departmentName && (
          <span className="text-muted-foreground text-xs">{change.departmentName}</span>
        )}
      </div>
      <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
        <span>{change.attendanceGroupName || L("Form:Empty")}</span>
        <span aria-hidden>·</span>
        <span className="tabular-nums">
          {formatPeriod(change.effectiveDate, change.expiryDate, L("App::AssignmentNoExpiry"))}
        </span>
      </div>
    </li>
  );
}

const EMPTY_BATCH_VALUES: BatchFormValues = {
  employeeIds: [],
  attendanceGroupId: "",
  effectiveDate: "",
  expiryDate: "",
  anchorDate: "",
  closeExistingManual: true,
};

export interface BatchDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  groupOptions: LookupOption[];
  groupWorkPatternTypes: Map<string, number>;
  submit: (value: BatchFormValues) => Promise<void>;
}

/** 字段顺序「先配内容再选人」，与排班批量改班（-override-dialog.tsx）一致：HR 先想清楚
 *  分去哪个考勤组、从哪天生效，最后才挑人。 */
export function BatchDialog(props: BatchDialogProps) {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  // 批量分配一次影响多人，表单校验通过后先停在确认框；真正的 props.submit 挪到
  // AlertDialogAction 里，pendingValue 兼作确认框的 open 状态与待提交值。
  const [pendingValue, setPendingValue] = useState<BatchFormValues | null>(null);
  const [plan, setPlan] = useState<BatchPlan | undefined>(undefined);
  const [confirming, setConfirming] = useState(false);

  const form = useAppForm(
    abpFormOptions<BatchFormValues>({
      defaultValues: EMPTY_BATCH_VALUES,
      schema: createBatchSchema(L, (groupId) => props.groupWorkPatternTypes.get(groupId)),
      // 预览放在表单的提交路径里：算不出计划就等于没通过校验，错误照常落在表单上，
      // 确认框不会带着一个空计划弹出来。
      submit: async (value) => {
        const preview = await postApiAttendanceAssignmentsBatchPreview(
          toBatchInput(
            value,
            assignmentAnchorVisibility(props.groupWorkPatternTypes.get(value.attendanceGroupId)).visible,
          ),
        );
        setPlan(preview);
        setPendingValue(value);
      },
    }),
  );

  const confirmSubmit = async () => {
    if (pendingValue === null) return;
    setConfirming(true);
    try {
      await props.submit(pendingValue);
      setPendingValue(null);
      setPlan(undefined);
    } catch (error) {
      // 确认框不走 form 的 onSubmitAsync 校验器，服务端拒绝（如与既有手工分配重叠）
      // 必须在这里显式转成 toast；否则静默吞掉会让 HR 误以为已经分好了。
      showBackendError(error);
    } finally {
      setConfirming(false);
    }
  };

  const counts = batchPlanCounts(plan);
  const groups = batchPlanGroups(plan);
  const rejected = batchPlanRejected(plan);

  return (
    <Fragment>
      <Dialog open={props.open} onOpenChange={props.onOpenChange}>
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>{L("App::AssignmentBatch")}</DialogTitle>
          </DialogHeader>

          <p className="text-muted-foreground text-sm">{L("App::AssignmentBatchIntro")}</p>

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

            <OptionalMarks>
              <form.AppField name="attendanceGroupId">
                {(field) => (
                  <field.SelectField
                    label={L("App::AssignmentGroup")}
                    required
                    options={props.groupOptions}
                  />
                )}
              </form.AppField>

              <form.AppField name="effectiveDate">
                {(field) => <field.DateField label={L("App::AssignmentEffectiveDate")} required />}
              </form.AppField>

              <form.AppField name="expiryDate">
                {(field) => (
                  <field.DateField
                    label={L("App::AssignmentExpiryDate")}
                    description={L("App::AssignmentExpiryHint")}
                  />
                )}
              </form.AppField>

              {/* 与单条表单同一口径：覆盖基准日只在所选组有相位（大小周/循环）时才有意义。 */}
              <form.Subscribe selector={(state) => state.values.attendanceGroupId}>
                {(attendanceGroupId) => {
                  const anchor = assignmentAnchorVisibility(
                    props.groupWorkPatternTypes.get(attendanceGroupId),
                  );
                  if (!anchor.visible) return null;
                  return (
                    <form.AppField name="anchorDate">
                      {(field) => (
                        <field.DateField
                          label={L(
                            anchor.isMondayOnly
                              ? "App::AssignmentAnchorOverrideMonday"
                              : "App::AssignmentAnchorOverrideDate",
                          )}
                          description={L(anchor.hintKey)}
                        />
                      )}
                    </form.AppField>
                  );
                }}
              </form.Subscribe>

              <div className="space-y-2">
                <form.AppField name="closeExistingManual">
                  {(field) => <field.SwitchField label={L("App::AssignmentBatchCloseExisting")} />}
                </form.AppField>
                <p className="text-sm text-muted-foreground">
                  {L("App::AssignmentBatchCloseExistingHint")}
                </p>
              </div>

              <form.AppField name="employeeIds">
                {(field) => (
                  <field.MultiComboboxField
                    label={L("App::AssignmentBatchEmployees")}
                    required
                    loadOptions={loadEmployeeOptions}
                  />
                )}
              </form.AppField>
            </OptionalMarks>

            <DialogFooter>
              <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
                {L("Form:Cancel")}
              </Button>
              <form.AppForm>
                <SubmitButton pending={confirming}>{L("App::AssignmentBatch")}</SubmitButton>
              </form.AppForm>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <AlertDialog
        open={pendingValue !== null}
        onOpenChange={(open) => {
          if (!open && !confirming) {
            setPendingValue(null);
            setPlan(undefined);
          }
        }}
      >
        <AlertDialogContent className="sm:max-w-xl">
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::AssignmentBatch")}</AlertDialogTitle>
            <AlertDialogDescription>
              {L(
                "App::BatchPlanSummary",
                counts.create,
                counts.truncate,
                counts.postpone,
                counts.delete,
                counts.override,
              )}
            </AlertDialogDescription>
          </AlertDialogHeader>

          {rejected.length > 0 && (
            <div className="space-y-1 rounded-md border border-status-warning/30 bg-status-warning/10 p-3 text-sm">
              <p>{L("App::BatchPlanRejected")}</p>
              <ul className="text-muted-foreground text-xs">
                {rejected.map((change) => (
                  <li key={change.employeeId}>{change.employeeName || change.employeeNo || ""}</li>
                ))}
              </ul>
            </div>
          )}

          <div className="max-h-80 space-y-4 overflow-y-auto">
            {groups.map((group) => (
              <section key={group.titleKey} className="space-y-1">
                <h3 className="font-medium text-sm">
                  {L(group.titleKey)}
                  <span className="ml-2 text-muted-foreground tabular-nums">{group.changes.length}</span>
                </h3>
                <ul>
                  {group.changes.map((change, index) => (
                    <BatchChangeRow key={`${change.employeeId}-${index}`} change={change} />
                  ))}
                </ul>
              </section>
            ))}
          </div>

          <AlertDialogFooter>
            <AlertDialogCancel disabled={confirming}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={confirming || rejected.length > 0}
              onClick={(event) => {
                // AlertDialogAction 是 Radix Close：默认点击会在同一事件里关闭本层，
                // 抢在 confirmSubmit 之前让 onOpenChange 读到旧值。阻止默认行为，
                // 改由 confirmSubmit 在成功时清空 pendingValue 来关闭。
                event.preventDefault();
                void confirmSubmit();
              }}
            >
              {confirming && <Loader2 className="animate-spin" />}
              {L("App::AssignmentBatch")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </Fragment>
  );
}
