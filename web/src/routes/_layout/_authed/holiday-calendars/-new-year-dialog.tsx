import type { Localize } from "@jcoder-stack/abp-react/react";
import { useLocalization } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import {
  postApiAttendanceHolidayCalendarsBody,
  postApiAttendanceHolidayCalendarsBodyCodeMax,
  postApiAttendanceHolidayCalendarsBodyYearMax,
  postApiAttendanceHolidayCalendarsBodyYearMin,
} from "@/api/schemas/holiday-calendar/holiday-calendar";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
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

/** 每年默认日历的编码；新建时编码留空即用它。 */
export const DEFAULT_CALENDAR_CODE = "DEFAULT";

export interface NewYearCalendarFormValues {
  year: number;
  /** 留空即 `DEFAULT`。 */
  code: string;
  name: string;
}

/** `year` 在生成的 body schema 里是 `.optional()`，只因 C# 侧没有 `[Required]`——业务上它必填，
 *  留空会以 0 提交、必被 `[Range(2000, 2100)]` 拒绝，故在 pick 之上收紧。 */
function createNewYearSchema(L: Localize) {
  return postApiAttendanceHolidayCalendarsBody.pick({ year: true, code: true, name: true }).extend({
    code: z.string().trim().max(postApiAttendanceHolidayCalendarsBodyCodeMax),
    year: z
      .number(L("App::CalendarYearRequired"))
      .min(postApiAttendanceHolidayCalendarsBodyYearMin)
      .max(postApiAttendanceHolidayCalendarsBodyYearMax),
    name: postApiAttendanceHolidayCalendarsBody.shape.name.trim(),
  });
}

export interface NewYearCalendarDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** 现有日历的最大年份 + 1；没有日历时为当年。 */
  defaultYear: number;
  submit: (value: NewYearCalendarFormValues) => Promise<void>;
}

/** 新建某年的日历：编码留空即 `DEFAULT`（该年默认日历），填别的编码另建一本供考勤组按编码选用；
 *  名称留空自动生成，启用位仍由行内「编辑」抽屉维护。 */
export function NewYearCalendarDialog(props: NewYearCalendarDialogProps) {
  const L = useLocalization();

  const form = useAppForm(
    abpFormOptions<NewYearCalendarFormValues>({
      defaultValues: { year: props.defaultYear, code: "", name: "" },
      schema: createNewYearSchema(L),
      submit: props.submit,
    }),
  );

  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::HolidayCalendar:NewYear")}</DialogTitle>
          <DialogDescription>{L("App::HolidayCalendar:NewYearHint")}</DialogDescription>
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
            <form.AppField name="year">
              {(field) => <field.NumberField label={L("App::CalendarYear")} required />}
            </form.AppField>

            <form.AppField name="code">
              {(field) => (
                <field.TextField
                  label={L("App::CalendarCode")}
                  placeholder={DEFAULT_CALENDAR_CODE}
                  description={L("App::HolidayCalendar:NewYearCodeHint")}
                />
              )}
            </form.AppField>

            <form.AppField name="name">
              {(field) => <field.TextField label={L("App::CalendarName")} />}
            </form.AppField>
          </OptionalMarks>

          <DialogFooter>
            <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
              {L("Form:Cancel")}
            </Button>
            <form.AppForm>
              <SubmitButton>{L("App::HolidayCalendar:NewYear")}</SubmitButton>
            </form.AppForm>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
