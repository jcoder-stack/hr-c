import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Loader2 } from "lucide-react";
import { Fragment, useEffect, useState } from "react";
import { toast } from "sonner";
import {
  postApiAttendanceAssignmentRulesIdPrioritise,
  postApiAttendanceAssignmentRulesIdPrioritisePreview,
} from "@/api/endpoints/assignment-rule/assignment-rule";
import {
  postApiAttendanceAssignmentsBatch,
  postApiAttendanceAssignmentsBatchPreview,
} from "@/api/endpoints/employee-assignment/employee-assignment";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import {
  type ConflictingRule,
  type ExpansionPlan,
  highestPriorityLoser,
} from "@/components/attendance/expansion-plan";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { ExpansionPlanDialog } from "@/components/attendance/expansion-plan-dialog";
import type { LookupOption } from "@/components/attendance/lookups";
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
  type BatchPlan,
  batchPlanCounts,
  batchPlanGroups,
  batchPlanRejected,
} from "@/routes/_layout/_authed/assignments/-batch-plan";

function ruleLabel(rule: ConflictingRule): string {
  return [rule.targetName, rule.attendanceGroupName].filter(Boolean).join(" → ");
}

export interface PrioritiseDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  rules: ConflictingRule[];
  onApplied: () => void;
}

/** 「让一条规则优先」：单选胜出规则，预览与执行都只对优先级最高的落败规则调一次。 */
export function PrioritiseDialog(props: PrioritiseDialogProps) {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  const [winnerId, setWinnerId] = useState<string | undefined>(undefined);
  const [plan, setPlan] = useState<ExpansionPlan | null>(null);
  const [previewing, setPreviewing] = useState(false);
  const [confirming, setConfirming] = useState(false);

  useEffect(() => {
    if (props.open) {
      setWinnerId(props.rules[0]?.ruleId);
      setPlan(null);
    }
  }, [props.open, props.rules]);

  const loser = highestPriorityLoser(props.rules, winnerId);

  const preview = async () => {
    if (!winnerId || !loser) return;
    setPreviewing(true);
    try {
      const result = await postApiAttendanceAssignmentRulesIdPrioritisePreview(winnerId, {
        belowRuleId: loser.ruleId ?? "",
      });
      setPlan(result);
    } catch (error) {
      showBackendError(error);
    } finally {
      setPreviewing(false);
    }
  };

  const apply = async () => {
    if (!winnerId || !loser) return;
    setConfirming(true);
    try {
      await postApiAttendanceAssignmentRulesIdPrioritise(winnerId, { belowRuleId: loser.ruleId ?? "" });
      toast.success(L("App::SetupIssuePrioritiseApplied"));
      setPlan(null);
      props.onOpenChange(false);
      props.onApplied();
    } catch (error) {
      showBackendError(error);
    } finally {
      setConfirming(false);
    }
  };

  return (
    <Fragment>
      <Dialog
        open={props.open && plan === null}
        onOpenChange={(open) => {
          if (!open) props.onOpenChange(false);
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>{L("App::SetupIssuePrioritiseRule")}</DialogTitle>
          </DialogHeader>

          <p className="text-muted-foreground text-sm">{L("App::SetupIssuePrioritiseHint")}</p>

          <fieldset className="space-y-2">
            {props.rules.map((rule) => (
              <label key={rule.ruleId} className="flex items-center gap-2 text-sm">
                <input
                  type="radio"
                  name="winner"
                  className="accent-primary"
                  checked={winnerId === rule.ruleId}
                  onChange={() => setWinnerId(rule.ruleId)}
                />
                {ruleLabel(rule)}
              </label>
            ))}
          </fieldset>

          <DialogFooter>
            <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
              {L("Form:Cancel")}
            </Button>
            <Button type="button" disabled={previewing || !winnerId} onClick={() => void preview()}>
              {previewing && <Loader2 className="animate-spin" />}
              {L("App::SetupIssuePreviewImpact")}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <ExpansionPlanDialog
        open={props.open && plan !== null}
        title={L("App::SetupIssuePrioritiseRule")}
        plan={plan ?? undefined}
        onSettle={(confirmed) => {
          if (confirmed) {
            void apply();
          } else if (!confirming) {
            setPlan(null);
          }
        }}
      />
    </Fragment>
  );
}

export interface AssignGroupOnlyDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  employeeId: string;
  employeeName?: string;
  /** 候选考勤组：冲突双方的组在前，其余组随后（去重，见调用方拼装）。 */
  groupOptions: LookupOption[];
  groupWorkPatternTypes: Map<string, number>;
  /** 生效日默认冲突开始日（SetupIssueDto.gapFrom）。 */
  defaultEffectiveDate: string;
  onApplied: () => void;
}

const EMPTY_BATCH_VALUES: BatchFormValues = {
  employeeIds: [],
  attendanceGroupId: "",
  effectiveDate: "",
  expiryDate: "",
  anchorDate: "",
  closeExistingManual: true,
};

/**
 * 「只给此人指定考勤组」：复用批量分配同一套接口（PreviewBatch / 批量创建），employeeIds
 * 固定成这一人，`closeExistingManual` 恒为 true——冲突本来就没有自动分配，此处只是手工兜底,
 * 不该再让 HR 面对「与已有手工分配重叠即整体拒绝」这个批量场景才有意义的开关。
 */
export function AssignGroupOnlyDialog(props: AssignGroupOnlyDialogProps) {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  const [pendingValue, setPendingValue] = useState<BatchFormValues | null>(null);
  const [plan, setPlan] = useState<BatchPlan | undefined>(undefined);
  const [confirming, setConfirming] = useState(false);

  const defaultValues: BatchFormValues = {
    ...EMPTY_BATCH_VALUES,
    employeeIds: [props.employeeId],
    effectiveDate: props.defaultEffectiveDate,
  };

  const form = useAppForm(
    abpFormOptions<BatchFormValues>({
      defaultValues,
      schema: createBatchSchema(L, (groupId) => props.groupWorkPatternTypes.get(groupId)),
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

  useEffect(() => {
    if (props.open) {
      form.reset(defaultValues);
      setPendingValue(null);
      setPlan(undefined);
    }
    // defaultValues 由 props 派生，随 open 一起重建；只在开合与目标人/日期变化时重置，
    // 不能把 defaultValues 自身放进依赖——它每次渲染都是新对象，会导致每次渲染都 reset。
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [props.open, props.employeeId, props.defaultEffectiveDate]);

  const confirmSubmit = async () => {
    if (pendingValue === null) return;
    setConfirming(true);
    try {
      const result = await postApiAttendanceAssignmentsBatch(
        toBatchInput(
          pendingValue,
          assignmentAnchorVisibility(props.groupWorkPatternTypes.get(pendingValue.attendanceGroupId))
            .visible,
        ),
      );
      toast.success(L.plural("App::AssignmentBatchDone", result.items?.length ?? 0));
      setPendingValue(null);
      setPlan(undefined);
      props.onOpenChange(false);
      props.onApplied();
    } catch (error) {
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
      <Dialog
        open={props.open && pendingValue === null}
        onOpenChange={(open) => {
          if (!open) props.onOpenChange(false);
        }}
      >
        <DialogContent className="sm:max-w-md">
          <DialogHeader>
            <DialogTitle>{L("App::SetupIssueAssignGroupOnly")}</DialogTitle>
          </DialogHeader>

          <p className="text-muted-foreground text-sm">
            {L("App::SetupIssueAssignGroupOnlyHint", props.employeeName ?? "")}
          </p>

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
            </OptionalMarks>

            <DialogFooter>
              <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
                {L("Form:Cancel")}
              </Button>
              <form.AppForm>
                <SubmitButton>{L("App::SetupIssueAssignGroupOnly")}</SubmitButton>
              </form.AppForm>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      <AlertDialog
        open={props.open && pendingValue !== null}
        onOpenChange={(open) => {
          if (!open && !confirming) {
            setPendingValue(null);
            setPlan(undefined);
          }
        }}
      >
        <AlertDialogContent className="sm:max-w-xl">
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::SetupIssueAssignGroupOnly")}</AlertDialogTitle>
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
            </div>
          )}

          <div className="max-h-80 space-y-4 overflow-y-auto">
            {groups.map((group) => (
              <section key={group.titleKey} className="space-y-1">
                <h3 className="font-medium text-sm">
                  {L(group.titleKey)}
                  <span className="ml-2 text-muted-foreground tabular-nums">{group.changes.length}</span>
                </h3>
              </section>
            ))}
          </div>

          <AlertDialogFooter>
            <AlertDialogCancel disabled={confirming}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={confirming || rejected.length > 0}
              onClick={(event) => {
                event.preventDefault();
                void confirmSubmit();
              }}
            >
              {confirming && <Loader2 className="animate-spin" />}
              {L("App::SetupIssueAssignGroupOnly")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </Fragment>
  );
}
