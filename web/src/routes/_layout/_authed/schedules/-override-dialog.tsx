import type { Localize } from "@jcoder-stack/abp-react/react";
import { useLocalization } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import {
  postApiAttendanceScheduleOverridesBatchBodyReasonMax,
  postApiAttendanceScheduleOverridesBatchBodyTargetIdsMax,
} from "@/api/schemas/schedule-override/schedule-override";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { type LookupOption, loadEmployeeOptions } from "@/components/attendance/lookups";
import { OptionalMarks, useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { OVERRIDE_KIND } from "@/routes/_layout/_authed/schedules/-roster";

export interface OverrideFormValues {
  kind: string;
  shiftId: string;
  range: { from: string; to: string };
  reason: string;
  employeeIds: string[];
}

function createOverrideSchema(L: Localize) {
  return z
    .object({
      kind: z.string(),
      shiftId: z.string(),
      range: z.object({ from: z.string(), to: z.string() }),
      reason: z.string().max(postApiAttendanceScheduleOverridesBatchBodyReasonMax),
      employeeIds: z
        .array(z.string())
        .min(1, L("App::Roster:EmployeesRequired"))
        .max(postApiAttendanceScheduleOverridesBatchBodyTargetIdsMax),
    })
    .superRefine((value, ctx) => {
      if (value.kind === String(OVERRIDE_KIND.ScheduledWorkday) && !value.shiftId) {
        ctx.addIssue({ code: "custom", path: ["shiftId"], message: L("App::ShiftRequired") });
      }
      if (!value.range.from || !value.range.to) {
        ctx.addIssue({ code: "custom", path: ["range"], message: L("App::Roster:RangeRequired") });
      }
    });
}

export interface OverrideDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  shiftOptions: LookupOption[];
  /** 当前视图里的员工，既做「选本视图全部」的来源，也给远程搜索喂已知 label，chips 才不会显示成 id。 */
  viewEmployees: LookupOption[];
  viewRange: { from: string; to: string };
  submit: (value: OverrideFormValues) => Promise<void>;
}

/** 字段顺序是「先配内容再选人」：HR 先想清楚改成什么班、改哪几天，最后才挑人。 */
export function OverrideDialog(props: OverrideDialogProps) {
  const L = useLocalization();

  const form = useAppForm(
    abpFormOptions<OverrideFormValues>({
      defaultValues: {
        kind: String(OVERRIDE_KIND.ScheduledWorkday),
        shiftId: "",
        range: { from: props.viewRange.from, to: props.viewRange.from },
        reason: "",
        employeeIds: [],
      },
      schema: createOverrideSchema(L),
      submit: props.submit,
    }),
  );

  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::Roster:BulkOverride")}</DialogTitle>
          <DialogDescription>{L("App::Roster:BulkOverrideHint")}</DialogDescription>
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
            <form.AppField name="kind">
              {(field) => (
                <field.SelectField
                  label={L("App::Roster:Kind")}
                  required
                  options={[
                    {
                      value: String(OVERRIDE_KIND.ScheduledWorkday),
                      label: L("App::DayKind:ScheduledWorkday"),
                    },
                    { value: String(OVERRIDE_KIND.RestDay), label: L("App::DayKind:RestDay") },
                    {
                      value: String(OVERRIDE_KIND.PaidRestDay),
                      label: L("App::DayKind:PaidRestDay"),
                    },
                  ]}
                />
              )}
            </form.AppField>

            <form.Subscribe selector={(state) => state.values.kind}>
              {(kind) =>
                kind === String(OVERRIDE_KIND.ScheduledWorkday) ? (
                  <form.AppField name="shiftId">
                    {(field) => (
                      <field.ComboboxField
                        label={L("App::Roster:Shift")}
                        required
                        options={props.shiftOptions}
                      />
                    )}
                  </form.AppField>
                ) : null
              }
            </form.Subscribe>

            <form.AppField name="range">
              {(field) => <field.DateRangeField label={L("App::Roster:DateRange")} required />}
            </form.AppField>

            <form.Subscribe selector={(state) => state.values.range}>
              {(range) =>
                range.from < props.viewRange.from || range.to > props.viewRange.to ? (
                  <p className="text-sm text-muted-foreground">{L("App::Roster:RangeOutOfView")}</p>
                ) : null
              }
            </form.Subscribe>

            <form.AppField name="reason">
              {(field) => <field.TextField label={L("App::Roster:Reason")} />}
            </form.AppField>

            <form.AppField name="employeeIds">
              {(field) => (
                <div className="space-y-2">
                  <field.MultiComboboxField
                    label={L("App::Roster:Employees")}
                    required
                    options={props.viewEmployees}
                    loadOptions={loadEmployeeOptions}
                  />
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() =>
                      field.handleChange(props.viewEmployees.map((option) => option.value))
                    }
                  >
                    {L("App::Roster:SelectAllInView")}
                  </Button>
                </div>
              )}
            </form.AppField>
          </OptionalMarks>

          <DialogFooter>
            <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
              {L("Form:Cancel")}
            </Button>
            <form.AppForm>
              <SubmitButton>{L("App::Roster:BulkOverride")}</SubmitButton>
            </form.AppForm>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
