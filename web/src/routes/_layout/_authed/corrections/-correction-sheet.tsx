import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Download } from "lucide-react";
import type { JcStackAttendanceCorrectionCorrectionDto as CorrectionDto } from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  CORRECTION_KIND_KEYS,
  CORRECTION_STATUS_KEYS,
  CORRECTION_STATUS_TONE,
} from "@/components/attendance/corrections";
import { systemRevokeReason } from "@/components/attendance/confirm-review";
import { correctionAttachmentUrl } from "@/components/attendance/download";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Sheet, SheetContent, SheetHeader, SheetTitle } from "@/components/ui/sheet";

function Row(props: { label: string; children: React.ReactNode }) {
  return (
    <div className="flex items-baseline justify-between gap-4 border-b border-border py-2 last:border-b-0">
      <dt className="text-sm text-muted-foreground">{props.label}</dt>
      <dd className="text-sm">{props.children}</dd>
    </div>
  );
}

/** 纠正明细：只读。记录只增不删，抽屉里没有编辑态，作废走列表的行动作。 */
export function CorrectionSheet(props: {
  correction: CorrectionDto;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { correction } = props;
  const systemReason = systemRevokeReason(correction);
  const kindKey = correction.kind === undefined ? undefined : CORRECTION_KIND_KEYS[correction.kind];
  const statusKey =
    correction.status === undefined ? undefined : CORRECTION_STATUS_KEYS[correction.status];

  return (
    <Sheet open={props.open} onOpenChange={props.onOpenChange}>
      <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-lg">
        <SheetHeader className="gap-1 px-5 pt-5 pb-4 pr-12">
          <SheetTitle>{kindKey ? L(kindKey) : L("App::Corrections")}</SheetTitle>
          {statusKey !== undefined && correction.status !== undefined ? (
            <div>
              <StatusBadge status={CORRECTION_STATUS_TONE[correction.status] ?? "neutral"}>
                {L(statusKey)}
              </StatusBadge>
            </div>
          ) : null}
        </SheetHeader>

        <div className="flex flex-1 flex-col gap-5 overflow-y-auto px-5 pb-5">
          <dl className="rounded-lg border bg-card px-4">
            <Row label={L("App::SummaryEmployee")}>
              {correction.employeeName ?? correction.employeeNo ?? "—"}
            </Row>
            <Row label={L("App::CorrectionDates")}>
              <span className="tabular-nums">
                {correction.dateFrom} ~ {correction.dateTo}
              </span>
            </Row>
            <Row label={L("App::CorrectionDetail")}>{correction.detail || "—"}</Row>
            <Row label={L("App::CorrectionReason")}>{correction.reason}</Row>
            <Row label={L("App::CorrectionCreator")}>
              {correction.creatorName ?? "—"} ·{" "}
              <span className="tabular-nums">{formatInstant(correction.creationTime, timeZone)}</span>
            </Row>
            {correction.revokedReason ? (
              <Row label={L("App::CorrectionRevokedReason")}>
                {systemReason
                  ? L("App::CorrectionRevokedBySystem", systemReason)
                  : `${correction.revokedReason} · ${correction.revokedByName ?? "—"}`}
                {" · "}
                <span className="tabular-nums">
                  {formatInstant(correction.revokedAtUtc, timeZone)}
                </span>
              </Row>
            ) : null}
          </dl>

          <div className="space-y-2">
            <h3 className="text-sm font-medium">{L("App::CorrectionAttachments")}</h3>
            {correction.attachments?.length ? (
              <ul className="space-y-1">
                {correction.attachments.map((attachment) => (
                  <li key={attachment.id}>
                    {/* 与其余导出同一写法：`<a href>` 不带 download，文件名交给后端的
                        content-disposition，错误响应也才会正常显示而不是存成空文件。 */}
                    <Button asChild variant="outline" size="sm">
                      <a href={correctionAttachmentUrl(correction.id ?? "", attachment.id ?? "")}>
                        <Download width={14} height={14} />
                        {attachment.fileName}
                      </a>
                    </Button>
                  </li>
                ))}
              </ul>
            ) : (
              <p className="text-sm text-muted-foreground">{L("App::CorrectionNoAttachments")}</p>
            )}
          </div>
        </div>
      </SheetContent>
    </Sheet>
  );
}
