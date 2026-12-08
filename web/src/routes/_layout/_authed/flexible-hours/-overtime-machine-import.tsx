import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { getGetApiAttendanceImportsQueryKey, usePostApiAttendanceImports } from "@/api/endpoints/import/import";
import type { JcStackAttendanceImportImportBatchDto as Batch } from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { acceptedFiles, IMPORT_BATCH_STATUS, IMPORT_KIND } from "@/routes/_layout/_authed/imports/-imports";
import { refreshOvertimeMachine } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";

/** 照后端 ImportSkipReason：同一分钟重复、内容没有变化（已存在的卡）。 */
const SKIP_DUPLICATE_MINUTE = 3;
const SKIP_NO_CHANGE = 7;

const skipCount = (batch: Batch, reason: number) =>
  (batch.skips ?? []).find((skip) => skip.reason === reason)?.count ?? 0;

/** 弹性时长页的导入对话框。 */
export function OvertimeMachineImportDialog(props: { onClose: () => void }) {
  const L = useLocalization();
  const [busy, setBusy] = useState(false);
  return (
    <Dialog open onOpenChange={(open) => (open || busy ? undefined : props.onClose())}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::OvertimeMachine:Import")}</DialogTitle>
          <DialogDescription>{L("App::ImportKindHint:OvertimeMachine")}</DialogDescription>
        </DialogHeader>
        <OvertimeMachineImportPanel onClose={props.onClose} onBusyChange={setBusy} />
      </DialogContent>
    </Dialog>
  );
}

/**
 * 先试运行看数，再用同一个文件正式导入；换了文件就要重新预览。
 * 弹性时长页与【导入】页逐个导入共用这一套，外面的对话框由调用方提供。
 */
export function OvertimeMachineImportPanel(props: { onClose: () => void; onBusyChange?: (busy: boolean) => void }) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { mutateAsync } = usePostApiAttendanceImports();
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<Batch | null>(null);
  const [busy, setBusyState] = useState(false);
  const setBusy = (value: boolean) => {
    setBusyState(value);
    props.onBusyChange?.(value);
  };
  const failed = preview?.status === IMPORT_BATCH_STATUS.Failed;

  const run = async (dryRun: boolean) => {
    if (!file) return;
    setBusy(true);
    try {
      const batch = await mutateAsync({ data: { Kind: IMPORT_KIND.OvertimeMachine, DryRun: dryRun, File: file } });
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceImportsQueryKey() });
      if (dryRun || batch.status === IMPORT_BATCH_STATUS.Failed) {
        setPreview(batch);
        return;
      }
      await refreshOvertimeMachine(queryClient);
      toast.success(L("App::OvertimeMachine:Imported", batch.created ?? 0));
      props.onClose();
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <div className="space-y-2">
        <Label htmlFor="overtime-machine-file">{L("App::ImportFile")}</Label>
        <Input
          id="overtime-machine-file"
          type="file"
          accept={acceptedFiles(IMPORT_KIND.OvertimeMachine)}
          disabled={busy}
          onChange={(event) => {
            setFile(event.target.files?.[0] ?? null);
            setPreview(null);
          }}
        />
      </div>
      {preview ? failed ? <Failure batch={preview} /> : <Preview batch={preview} /> : null}
      <DialogFooter>
        <Button type="button" variant="ghost" disabled={busy} onClick={props.onClose}>
          {L("Form:Cancel")}
        </Button>
        {file ? (
          <Button type="button" disabled={busy} onClick={() => void run(!preview || failed)}>
            {busy ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
            {L(preview && !failed ? "App::OvertimeMachine:ImportConfirm" : "App::OvertimeMachine:ImportPreview")}
          </Button>
        ) : null}
      </DialogFooter>
    </>
  );
}

function Failure({ batch }: { batch: Batch }) {
  const L = useLocalization();
  return (
    <Alert variant="destructive">
      <AlertTitle>{L("App::ImportFailureMessage")}</AlertTitle>
      <AlertDescription className="whitespace-pre-wrap">{batch.failureMessage}</AlertDescription>
    </Alert>
  );
}

/** 第 0 行是整份的人数说明，其余行是待对应的人，文字照后端原样显示。 */
function Preview({ batch }: { batch: Batch }) {
  const L = useLocalization();
  const rows = batch.rows ?? [];
  const summary = rows.filter((row) => row.rowNo === 0);
  const warnings = rows.filter((row) => row.rowNo !== 0);
  const repeated = skipCount(batch, SKIP_DUPLICATE_MINUTE);
  return (
    <div className="space-y-3 text-sm">
      {summary.map((row) => (
        <p key={row.message}>{row.message}</p>
      ))}
      <dl className="grid grid-cols-3 gap-3 rounded-xl border p-3">
        <Count label={L("App::OvertimeMachine:Cards")} value={batch.totalRows ?? 0} />
        <Count label={L("App::OvertimeMachine:NewCards")} value={batch.created ?? 0} />
        <Count label={L("App::OvertimeMachine:ExistingCards")} value={skipCount(batch, SKIP_NO_CHANGE)} />
        {repeated > 0 ? <Count label={L("App::OvertimeMachine:RepeatedCards")} value={repeated} /> : null}
      </dl>
      {warnings.length > 0 ? (
        <ul className="max-h-48 space-y-1 overflow-y-auto text-muted-foreground">
          {warnings.map((row) => (
            <li key={row.rowNo}>{row.message}</li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

function Count(props: { label: string; value: number }) {
  return (
    <div>
      <dt className="text-muted-foreground">{props.label}</dt>
      <dd className="text-lg tabular-nums">{props.value}</dd>
    </div>
  );
}
