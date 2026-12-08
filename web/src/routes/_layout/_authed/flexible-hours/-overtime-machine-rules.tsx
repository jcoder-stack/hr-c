import { type Localize, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Plus } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  useDeleteApiAttendanceOvertimeMachineRulesId,
  useGetApiAttendanceOvertimeMachineRules,
  useGetApiAttendanceOvertimeMachineTarget,
  usePostApiAttendanceOvertimeMachineRules,
  usePutApiAttendanceOvertimeMachineTarget,
} from "@/api/endpoints/overtime-machine/overtime-machine";
import type { JcStackAttendanceOvertimeMachineOvertimeMachineRuleDto as RuleDto } from "@/api/models";
import { postApiAttendanceOvertimeMachineRulesBody } from "@/api/schemas/overtime-machine/overtime-machine";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useAttendanceGroupOptions } from "@/components/attendance/lookups";
import { toDateInput, toTimeInput, toTimeSpan } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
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
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import { refreshOvertimeMachine } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";
import { useLocalTable } from "@/routes/_layout/_authed/periods/$code/frontline/-reconcile-parts";

function StoppedCell({ rule }: { rule: RuleDto }) {
  const L = useLocalization();
  return (
    <StatusBadge status={rule.stopped ? "neutral" : "success"}>
      {L(rule.stopped ? "App::OvertimeMachine:RuleStopped" : "App::OvertimeMachine:RuleActive")}
    </StatusBadge>
  );
}

const col = createAbpColumns<RuleDto>();

const columns: TableColumnDef<RuleDto>[] = [
  col.text("attendanceGroupName", "App::SummaryAttendanceGroup", { enableSorting: false }),
  col.display({
    id: "effectiveFrom",
    header: columnHeader("App::OvertimeMachine:EffectiveFrom"),
    cell: ({ row }) => <span className="tabular-nums">{toDateInput(row.original.effectiveFrom)}</span>,
  }),
  col.display({
    id: "startTime",
    header: columnHeader("App::OvertimeMachine:StartTime"),
    cell: ({ row }) => <span className="tabular-nums">{toTimeInput(row.original.startTime) || "—"}</span>,
  }),
  col.display({
    id: "nightCutoff",
    header: columnHeader("App::OvertimeMachine:NightCutoff"),
    cell: ({ row }) => <span className="tabular-nums">{toTimeInput(row.original.nightCutoff) || "—"}</span>,
  }),
  col.display({
    id: "minLastPunch",
    header: columnHeader("App::OvertimeMachine:MinLastPunch"),
    cell: ({ row }) => <span className="tabular-nums">{toTimeInput(row.original.minLastPunch) || "—"}</span>,
  }),
  col.display({
    id: "lunch",
    header: columnHeader("App::OvertimeMachine:Lunch"),
    cell: ({ row }) => (
      <span className="tabular-nums">
        {row.original.lunchStart && row.original.lunchEnd
          ? `${toTimeInput(row.original.lunchStart)}–${toTimeInput(row.original.lunchEnd)}`
          : "—"}
      </span>
    ),
  }),
  col.display({
    id: "state",
    header: columnHeader("App::OvertimeMachine:RuleState"),
    cell: ({ row }) => <StoppedCell rule={row.original} />,
  }),
];

const NONE: RuleDto[] = [];

export function OvertimeMachineRules() {
  const L = useLocalization();
  const query = useGetApiAttendanceOvertimeMachineRules();
  return (
    <div className="space-y-3">
      <TargetRow />
      <p className="text-sm text-muted-foreground">{L("App::OvertimeMachine:RulesHint")}</p>
      {query.isError ? (
        <LoadFailed
          text={L("App::OvertimeMachine:RulesLoadFailed")}
          busy={query.isFetching}
          onRetry={() => void query.refetch()}
        />
      ) : query.isPending ? (
        <Skeleton className="h-32 w-full" />
      ) : (
        <RuleTable rules={query.data.items ?? NONE} />
      )}
    </div>
  );
}

function RuleTable({ rules }: { rules: RuleDto[] }) {
  const L = useLocalization();
  const canEdit = usePermissionChecker()(AttendancePermissions.AttendanceGroups.Update);
  const [editing, setEditing] = useState<RuleDto | "new" | null>(null);
  const [deleting, setDeleting] = useState<RuleDto | null>(null);
  const menu = useCallback(
    (rule: RuleDto) => (
      <>
        <DropdownMenuItem onSelect={() => setEditing(rule)}>{L("Form:Edit")}</DropdownMenuItem>
        <DropdownMenuItem variant="destructive" onSelect={() => setDeleting(rule)}>
          {L("Crud:Delete")}
        </DropdownMenuItem>
      </>
    ),
    [L],
  );
  const t = useLocalTable(rules, columns, false, canEdit ? menu : undefined);
  return (
    <>
      <t.Table empty={L("App::OvertimeMachine:RulesEmpty")}>
        <t.Toolbar>
          {canEdit ? (
            <Button type="button" size="sm" variant="outline" onClick={() => setEditing("new")}>
              <Plus width={14} height={14} />
              {L("App::OvertimeMachine:RuleNew")}
            </Button>
          ) : null}
        </t.Toolbar>
      </t.Table>
      {editing ? (
        <RuleDialog rule={editing === "new" ? undefined : editing} rules={rules} onClose={() => setEditing(null)} />
      ) : null}
      {deleting ? <DeleteRuleDialog rule={deleting} onClose={() => setDeleting(null)} /> : null}
    </>
  );
}

interface RuleValues {
  attendanceGroupId: string;
  effectiveFrom: string;
  startTime: string;
  nightCutoff: string;
  minLastPunch: string;
  lunchStart: string;
  lunchEnd: string;
  stopped: boolean;
}

/** 起算与截止由业务方定，两个时刻与生效日都不预填。 */
const EMPTY: RuleValues = {
  attendanceGroupId: "",
  effectiveFrom: "",
  startTime: "",
  nightCutoff: "",
  minLastPunch: "",
  lunchStart: "",
  lunchEnd: "",
  stopped: false,
};

/** `taken` 给了就不许撞已有的组与生效日：后端会直接覆盖那一条。 */
function createRuleSchema(L: Localize, taken: RuleDto[]) {
  return postApiAttendanceOvertimeMachineRulesBody
    .extend({
      attendanceGroupId: z.string().min(1, L("Form:Required")),
      effectiveFrom: z.string().min(1, L("Form:Required")),
      startTime: z.string(),
      nightCutoff: z.string(),
      minLastPunch: z.string(),
      lunchStart: z.string(),
      lunchEnd: z.string(),
      stopped: z.boolean(),
    })
    .superRefine((value, ctx) => {
      for (const path of ["startTime", "nightCutoff"] as const) {
        if (!value.stopped && !value[path]) ctx.addIssue({ code: "custom", path: [path], message: L("Form:Required") });
      }
      // 同一天内比较，HH:mm 字符串的字典序就是时刻先后
      if (!value.stopped && value.minLastPunch && value.startTime && value.minLastPunch <= value.startTime) {
        ctx.addIssue({ code: "custom", path: ["minLastPunch"], message: L("App::OvertimeMachine:MinLastPunchBeforeStart") });
      }
      if (!value.stopped && (value.lunchStart !== "") !== (value.lunchEnd !== "")) {
        ctx.addIssue({
          code: "custom",
          path: [value.lunchStart ? "lunchEnd" : "lunchStart"],
          message: L("App::OvertimeMachine:LunchBothRequired"),
        });
      } else if (!value.stopped && value.lunchStart && value.lunchEnd <= value.lunchStart) {
        ctx.addIssue({ code: "custom", path: ["lunchEnd"], message: L("App::OvertimeMachine:LunchEndBeforeStart") });
      }
      const duplicated = taken.some(
        (rule) =>
          rule.attendanceGroupId === value.attendanceGroupId && toDateInput(rule.effectiveFrom) === value.effectiveFrom,
      );
      if (duplicated) {
        ctx.addIssue({ code: "custom", path: ["effectiveFrom"], message: L("App::OvertimeMachine:RuleDuplicated") });
      }
    });
}

function RuleDialog(props: { rule: RuleDto | undefined; rules: RuleDto[]; onClose: () => void }) {
  const L = useLocalization();
  const { rule } = props;
  const queryClient = useQueryClient();
  const groupOptions = useAttendanceGroupOptions(rule?.attendanceGroupId);
  const { mutateAsync } = usePostApiAttendanceOvertimeMachineRules();
  const defaultValues = useMemo<RuleValues>(
    () =>
      rule
        ? {
            attendanceGroupId: rule.attendanceGroupId ?? "",
            effectiveFrom: toDateInput(rule.effectiveFrom),
            startTime: toTimeInput(rule.startTime),
            nightCutoff: toTimeInput(rule.nightCutoff),
            minLastPunch: toTimeInput(rule.minLastPunch),
            lunchStart: toTimeInput(rule.lunchStart),
            lunchEnd: toTimeInput(rule.lunchEnd),
            stopped: rule.stopped ?? false,
          }
        : EMPTY,
    [rule],
  );
  const form = useAppForm(
    abpFormOptions<RuleValues>({
      defaultValues,
      schema: createRuleSchema(L, rule ? NONE : props.rules),
      submit: async (value) => {
        await mutateAsync({
          data: {
            attendanceGroupId: value.attendanceGroupId,
            effectiveFrom: value.effectiveFrom,
            stopped: value.stopped,
            ...(value.stopped
              ? {}
              : {
                  startTime: toTimeSpan(value.startTime),
                  nightCutoff: toTimeSpan(value.nightCutoff),
                  // 保存是整条覆盖：不带就把已配的门槛与午休清掉
                  minLastPunch: toTimeSpan(value.minLastPunch),
                  lunchStart: toTimeSpan(value.lunchStart),
                  lunchEnd: toTimeSpan(value.lunchEnd),
                }),
          },
        });
        toast.success(L("Crud:Saved"));
        await refreshOvertimeMachine(queryClient);
        props.onClose();
      },
    }),
  );
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : props.onClose())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L(rule ? "App::OvertimeMachine:RuleEdit" : "App::OvertimeMachine:RuleNew")}</DialogTitle>
          <DialogDescription>{L("App::OvertimeMachine:RuleDialogHint")}</DialogDescription>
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
          <OptionalMarks>
            <form.AppField name="attendanceGroupId">
              {(field) => (
                <field.ComboboxField
                  label={L("App::SummaryAttendanceGroup")}
                  required
                  options={groupOptions}
                  disabled={rule !== undefined}
                />
              )}
            </form.AppField>
            <form.AppField name="effectiveFrom">
              {(field) => (
                <field.DateField label={L("App::OvertimeMachine:EffectiveFrom")} required disabled={rule !== undefined} />
              )}
            </form.AppField>
            <form.AppField name="stopped">
              {(field) => <field.SwitchField label={L("App::OvertimeMachine:StopFrom")} />}
            </form.AppField>
            <form.Subscribe selector={(state) => state.values.stopped}>
              {(stopped) =>
                stopped ? null : (
                  <>
                    <form.AppField name="startTime">
                      {(field) => <field.TimeField label={L("App::OvertimeMachine:StartTime")} required />}
                    </form.AppField>
                    <form.AppField name="nightCutoff">
                      {(field) => (
                        <field.TimeField
                          label={L("App::OvertimeMachine:NightCutoff")}
                          required
                          description={L("App::OvertimeMachine:NightCutoffHint")}
                        />
                      )}
                    </form.AppField>
                    <form.AppField name="minLastPunch">
                      {(field) => (
                        <field.TimeField
                          label={L("App::OvertimeMachine:MinLastPunch")}
                          description={L("App::OvertimeMachine:MinLastPunchHint")}
                        />
                      )}
                    </form.AppField>
                    <form.AppField name="lunchStart">
                      {(field) => <field.TimeField label={L("App::OvertimeMachine:LunchStart")} />}
                    </form.AppField>
                    <form.AppField name="lunchEnd">
                      {(field) => (
                        <field.TimeField
                          label={L("App::OvertimeMachine:LunchEnd")}
                          description={L("App::OvertimeMachine:LunchHint")}
                        />
                      )}
                    </form.AppField>
                  </>
                )
              }
            </form.Subscribe>
          </OptionalMarks>
          <DialogFooter>
            <Button type="button" variant="ghost" onClick={props.onClose}>
              {L("Form:Cancel")}
            </Button>
            <form.AppForm>
              <SubmitButton>{L("Form:Save")}</SubmitButton>
            </form.AppForm>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

function TargetRow() {
  const L = useLocalization();
  const canEdit = usePermissionChecker()(AttendancePermissions.AttendanceGroups.Update);
  const query = useGetApiAttendanceOvertimeMachineTarget();
  const [editing, setEditing] = useState(false);
  if (query.isError) {
    return (
      <LoadFailed
        text={L("App::OvertimeMachine:TargetLoadFailed")}
        busy={query.isFetching}
        onRetry={() => void query.refetch()}
      />
    );
  }
  if (query.isPending) return <Skeleton className="h-9 w-full" />;
  const hours = query.data.hours ?? null;
  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-1 rounded-xl border border-border bg-card px-4 py-2 text-sm">
      <span className="text-muted-foreground">{L("App::OvertimeMachine:TargetLabel")}</span>
      <span className="font-medium tabular-nums">{hours === null ? L("App::OvertimeMachine:TargetUnset") : hours}</span>
      {canEdit ? (
        <Button type="button" size="sm" variant="ghost" onClick={() => setEditing(true)}>
          {L("Form:Edit")}
        </Button>
      ) : null}
      <span className="basis-full text-xs text-muted-foreground">{L("App::OvertimeMachine:TargetHint")}</span>
      {editing ? <TargetDialog hours={hours} onClose={() => setEditing(false)} /> : null}
    </div>
  );
}

interface TargetValues {
  hours: number | null;
}

function TargetDialog(props: { hours: number | null; onClose: () => void }) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const { mutateAsync } = usePutApiAttendanceOvertimeMachineTarget();
  const schema = useMemo(
    () =>
      z.object({
        hours: z
          .number()
          .nullable()
          .refine((value) => value === null || value > 0, L("App::OvertimeMachine:TargetPositive")),
      }),
    [L],
  );
  const form = useAppForm(
    abpFormOptions<TargetValues>({
      defaultValues: { hours: props.hours },
      schema,
      submit: async (value) => {
        await mutateAsync({ data: { hours: value.hours } });
        toast.success(L("Crud:Saved"));
        await refreshOvertimeMachine(queryClient);
        props.onClose();
      },
    }),
  );
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : props.onClose())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::OvertimeMachine:TargetLabel")}</DialogTitle>
          <DialogDescription>{L("App::OvertimeMachine:TargetHint")}</DialogDescription>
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
          <OptionalMarks>
            <form.AppField name="hours">
              {(field) => <field.NumberField label={L("App::OvertimeMachine:TargetLabel")} nullable step="0.5" />}
            </form.AppField>
          </OptionalMarks>
          <DialogFooter>
            <Button type="button" variant="ghost" onClick={props.onClose}>
              {L("Form:Cancel")}
            </Button>
            <form.AppForm>
              <SubmitButton>{L("Form:Save")}</SubmitButton>
            </form.AppForm>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

function DeleteRuleDialog(props: { rule: RuleDto; onClose: () => void }) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { mutateAsync, isPending } = useDeleteApiAttendanceOvertimeMachineRulesId();
  const submit = async () => {
    if (!props.rule.id) return;
    try {
      await mutateAsync({ id: props.rule.id });
      toast.success(L("Crud:Deleted"));
      await refreshOvertimeMachine(queryClient);
      props.onClose();
    } catch (error) {
      showError(error);
    }
  };
  return (
    <AlertDialog open onOpenChange={(open) => (open || isPending ? undefined : props.onClose())}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>
            {L(
              "App::OvertimeMachine:RuleDeleteTitle",
              props.rule.attendanceGroupName ?? "",
              toDateInput(props.rule.effectiveFrom),
            )}
          </AlertDialogTitle>
          <AlertDialogDescription>{L("App::OvertimeMachine:RuleDeleteHint")}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel disabled={isPending}>{L("Form:Cancel")}</AlertDialogCancel>
          <AlertDialogAction
            disabled={isPending}
            onClick={(event) => {
              event.preventDefault();
              void submit();
            }}
          >
            {L("Crud:Delete")}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}
