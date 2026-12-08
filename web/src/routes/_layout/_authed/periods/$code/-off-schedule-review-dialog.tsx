import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useId, useMemo, useState } from "react";
import { toast } from "sonner";
import { usePostApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviews } from "@/api/endpoints/schedule-anomaly/schedule-anomaly";
import type {
  JcStackAttendanceScheduleOffScheduleDayRowDto as DayRow,
  JcStackAttendanceScheduleOffScheduleReason as ReasonDto,
} from "@/api/models";
import { postApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviewsBodyNoteMax } from "@/api/schemas/schedule-anomaly/schedule-anomaly";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import {
  departmentCounts,
  OFF_SCHEDULE_REASON,
  type OffScheduleReason,
} from "@/routes/_layout/_authed/periods/$code/-off-schedule";

export const OFF_SCHEDULE_REASON_KEYS: Record<number, string> = {
  [OFF_SCHEDULE_REASON.Overtime]: "App::OffScheduleReason:Overtime",
  [OFF_SCHEDULE_REASON.Incidental]: "App::OffScheduleReason:Incidental",
  [OFF_SCHEDULE_REASON.Other]: "App::OffScheduleReason:Other",
};

const REASONS: OffScheduleReason[] = [
  OFF_SCHEDULE_REASON.Overtime,
  OFF_SCHEDULE_REASON.Incidental,
  OFF_SCHEDULE_REASON.Other,
];

export interface OffScheduleReviewDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  code: string;
  /** 勾选的人天，各带自己的日子；对话框打开期间不变。 */
  items: { date: string; row: DayRow }[];
  onReviewed: () => void | Promise<void>;
}

/** 「不用改」：把勾选的人天标为已核对，不改排班也不重算——原因只是标签，不进任何数字。 */
export function OffScheduleReviewDialog(props: OffScheduleReviewDialogProps) {
  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-xl">
        {props.open ? <ReviewForm {...props} /> : null}
      </DialogContent>
    </Dialog>
  );
}

function ReviewForm(props: OffScheduleReviewDialogProps) {
  const L = useLocalization();
  const noteId = useId();
  const showBackendError = useBackendErrorToast();
  const mark = usePostApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviews();
  // 不预选：原因是 HR 核对后的结论，默认选一个等于替他下了结论
  const [reason, setReason] = useState<OffScheduleReason | null>(null);
  const [reasonInvalid, setReasonInvalid] = useState(false);
  const [note, setNote] = useState("");
  const [noteInvalid, setNoteInvalid] = useState(false);

  const rows = useMemo(() => props.items.map((item) => item.row), [props.items]);
  const people = new Set(rows.map((row) => row.employeeId)).size;
  const days = new Set(props.items.map((item) => item.date)).size;
  // 一人可勾多天，部门人数要按人去重
  const departments = useMemo(
    () => departmentCounts([...new Map(rows.map((row) => [row.employeeId, row])).values()]),
    [rows],
  );
  // 「其他」没有备注就说不清是什么情况，等于没核对
  const noteRequired = reason === OFF_SCHEDULE_REASON.Other;

  const submit = async () => {
    const trimmed = note.trim();
    if (reason === null) {
      setReasonInvalid(true);
      return;
    }
    if (noteRequired && trimmed === "") {
      setNoteInvalid(true);
      return;
    }
    try {
      const written = await mark.mutateAsync({
        code: props.code,
        data: {
          items: props.items.map((item) => ({ employeeId: item.row.employeeId, date: item.date })),
          reason: reason as ReasonDto,
          note: trimmed === "" ? undefined : trimmed,
        },
      });
      toast.success(L("App::OffScheduleReview:Done", written));
      props.onOpenChange(false);
      await props.onReviewed();
    } catch (error) {
      showBackendError(error);
    }
  };

  return (
    <>
      <DialogHeader>
        <DialogTitle>{L("App::OffScheduleReview:Title", people, days)}</DialogTitle>
        <DialogDescription>{L("App::OffScheduleReview:Hint")}</DialogDescription>
      </DialogHeader>

      <div className="space-y-4 text-sm">
        <div className="space-y-2">
          <Label>{L("App::OffScheduleReview:Reason")}</Label>
          <ToggleGroup
            type="single"
            size="sm"
            variant="outline"
            value={reason === null ? "" : String(reason)}
            onValueChange={(value) => {
              if (value === "") return;
              setReason(Number(value) as OffScheduleReason);
              setReasonInvalid(false);
              setNoteInvalid(false);
            }}
          >
            {REASONS.map((value) => (
              <ToggleGroupItem key={value} value={String(value)}>
                {L(OFF_SCHEDULE_REASON_KEYS[value])}
              </ToggleGroupItem>
            ))}
          </ToggleGroup>
          {reasonInvalid ? <p className="text-destructive">{L("App::OffScheduleReview:ReasonMissing")}</p> : null}
        </div>

        <div className="space-y-2">
          <Label htmlFor={noteId}>
            {L(noteRequired ? "App::OffScheduleReview:NoteRequiredLabel" : "App::OffScheduleReview:Note")}
          </Label>
          <Textarea
            id={noteId}
            value={note}
            maxLength={postApiAttendancePeriodsCodeScheduleAnomaliesOffScheduleReviewsBodyNoteMax}
            placeholder={L("App::OffScheduleReview:NotePlaceholder")}
            aria-invalid={noteInvalid || undefined}
            onChange={(event) => {
              setNote(event.target.value);
              if (event.target.value.trim() !== "") setNoteInvalid(false);
            }}
          />
          {noteInvalid ? <p className="text-destructive">{L("App::OffScheduleReview:NoteMissing")}</p> : null}
        </div>

        <div className="max-h-64 space-y-2 overflow-y-auto">
          <p className="text-muted-foreground">
            {departments
              .map((d) => L("App::ScheduleAnomaly:DepartmentPeople", d.department || "—", d.people))
              .join("、")}
          </p>
          <details>
            <summary className="cursor-pointer text-muted-foreground">
              {L("App::OffScheduleReview:Details", people)}
            </summary>
            <p className="mt-1 text-muted-foreground">
              {rows
                .map((row) => (row.weComAccount ? `${row.employeeName}（${row.weComAccount}）` : row.employeeName))
                .join("、")}
            </p>
          </details>
        </div>
      </div>

      <DialogFooter>
        <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
          {L("Form:Cancel")}
        </Button>
        <Button type="button" disabled={mark.isPending} onClick={() => void submit()}>
          {L("App::OffScheduleReview:Confirm")}
        </Button>
      </DialogFooter>
    </>
  );
}
