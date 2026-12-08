import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { ChevronRight, Download, Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import {
  useGetApiAttendancePeriodsCodeBulkExcuseSummary,
  usePostApiAttendancePeriodsCodeBulkExcuseImport,
  usePostApiAttendancePeriodsCodeBulkExcusePreview,
} from "@/api/endpoints/bulk-excuse/bulk-excuse";
import type {
  JcStackAttendanceCorrectionBulkExcusePreviewDto as PreviewDto,
  JcStackAttendanceCorrectionBulkExcuseSkipDto as SkipDto,
} from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useAttendanceGroupOptions } from "@/components/attendance/lookups";
import { MultiCombobox } from "@/components/combobox/multi-combobox";
import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { AttendancePermissions } from "@/permissions";
import {
  bulkExcuseExportUrl,
  canImport,
  groupSkips,
  invalidateAfterBulkExcuse,
  SKIP_REASON_KEYS,
} from "@/routes/_layout/_authed/periods/$code/-bulk-excuse";

export interface BulkExcuseDialogProps {
  code: string;
  onClose: () => void;
}

/** 导出与导入在同一个对话框里：没有导出权限或新建纠正权限的那一块整块不显示。 */
export function BulkExcuseDialog(props: BulkExcuseDialogProps) {
  const L = useLocalization();
  const [busy, setBusy] = useState(false);
  return (
    <Dialog open onOpenChange={(open) => (open || busy ? undefined : props.onClose())}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{L("App::BulkExcuse:Title")}</DialogTitle>
          <DialogDescription>{L("App::BulkExcuse:Description")}</DialogDescription>
        </DialogHeader>
        <PermissionGuard policy={AttendancePermissions.Calculation.Default}>
          <BulkExcuseExportBlock code={props.code} />
        </PermissionGuard>
        <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
          <BulkExcuseImportBlock code={props.code} busy={busy} setBusy={setBusy} onDone={props.onClose} />
        </PermissionGuard>
        <DialogFooter>
          <Button type="button" variant="ghost" disabled={busy} onClick={props.onClose}>
            {L("Form:Cancel")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

/** 导出豁免表。给了 `attendanceGroupIds` 就由外面选考勤组（核算异常按类型导出），这里不再摆选择框。 */
export function BulkExcuseExportBlock(props: { code: string; attendanceGroupIds?: string[] }) {
  const L = useLocalization();
  const summary = useGetApiAttendancePeriodsCodeBulkExcuseSummary(props.code).data;
  const [ownGroupIds, setOwnGroupIds] = useState<string[]>([]);
  const attendanceGroupIds = props.attendanceGroupIds ?? ownGroupIds;
  const noAccount = summary?.noAccountPeople ?? 0;
  const concluded = summary?.concludedDays ?? 0;
  const today = summary?.todayDays ?? 0;

  return (
    <section className="space-y-3">
      <h2 className="text-sm font-medium">{L("App::BulkExcuse:Export")}</h2>
      {summary ? (
        <p className="text-sm text-muted-foreground tabular-nums">
          {L("App::BulkExcuse:Count", summary.people ?? 0, summary.days ?? 0)}
        </p>
      ) : null}
      {noAccount > 0 ? (
        <p className="text-sm text-muted-foreground">
          {L("App::BulkExcuse:NoAccount", noAccount, summary?.noAccountDays ?? 0)}
        </p>
      ) : null}
      {/* 核算异常的旷工天数比本表多的那部分：HR 已下过结论的天与今天，按全周期计 */}
      {concluded > 0 || today > 0 ? (
        <p className="text-sm text-muted-foreground tabular-nums">{L("App::BulkExcuse:Gap", concluded, today)}</p>
      ) : null}
      {props.attendanceGroupIds ? null : <GroupPicker values={ownGroupIds} onChange={setOwnGroupIds} />}
      {/* 下载走原生链接：文件名由 2xx 响应的 content-disposition 决定，错误响应会照常在新页显示 */}
      <Button asChild variant="outline">
        <a href={bulkExcuseExportUrl(props.code, attendanceGroupIds)}>
          <Download width={14} height={14} />
          {L("App::BulkExcuse:ExportSheet")}
        </a>
      </Button>
    </section>
  );
}

export function BulkExcuseImportBlock(props: { code: string; busy: boolean; setBusy: (busy: boolean) => void; onDone: () => void }) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { mutateAsync: previewAsync } = usePostApiAttendancePeriodsCodeBulkExcusePreview();
  const { mutateAsync: importAsync } = usePostApiAttendancePeriodsCodeBulkExcuseImport();
  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<PreviewDto | null>(null);
  const [previewedFile, setPreviewedFile] = useState<File | null>(null);
  const { busy, setBusy } = props;
  const previewed = preview !== null && previewedFile === file;

  const runPreview = async () => {
    if (!file) return;
    setBusy(true);
    try {
      setPreview(await previewAsync({ code: props.code, data: { File: file } }));
      setPreviewedFile(file);
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  };

  const runImport = async () => {
    if (!canImport(preview, previewedFile, file) || !file) return;
    setBusy(true);
    try {
      const result = await importAsync({ code: props.code, data: { File: file } });
      toast.success(L("App::BulkExcuse:Imported", result.days ?? 0, result.people ?? 0));
      await invalidateAfterBulkExcuse(queryClient, props.code);
      props.onDone();
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="space-y-3 border-t pt-4">
      <h2 className="text-sm font-medium">{L("App::BulkExcuse:Import")}</h2>
      <div className="space-y-2">
        <Label htmlFor="bulk-excuse-file">{L("App::ImportFile")}</Label>
        <Input
          id="bulk-excuse-file"
          type="file"
          accept=".xlsx"
          disabled={busy}
          onChange={(event) => {
            setFile(event.target.files?.[0] ?? null);
            setPreview(null);
            setPreviewedFile(null);
          }}
        />
      </div>
      {previewed && preview ? <PreviewResult preview={preview} /> : null}
      {file ? (
        previewed ? (
          // 有错误时按钮留着但不可点：错误清单就在上面，HR 改好文件重新上传即可
          <Button type="button" disabled={busy || !canImport(preview, previewedFile, file)} onClick={() => void runImport()}>
            {busy ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
            {L("App::BulkExcuse:ImportConfirm")}
          </Button>
        ) : (
          <Button type="button" disabled={busy} onClick={() => void runPreview()}>
            {busy ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
            {L("App::BulkExcuse:Preview")}
          </Button>
        )
      ) : null}
    </section>
  );
}

function GroupPicker(props: { values: string[]; onChange: (values: string[]) => void }) {
  const L = useLocalization();
  const groups = useAttendanceGroupOptions();
  return (
    <div className="space-y-2">
      <Label>{L("App::BulkExcuse:AttendanceGroups")}</Label>
      <MultiCombobox
        values={props.values}
        onChange={props.onChange}
        options={groups}
        placeholder={L("App::BulkExcuse:AttendanceGroupsAll")}
      />
    </div>
  );
}

function PreviewResult({ preview }: { preview: PreviewDto }) {
  const L = useLocalization();
  const errors = preview.errors ?? [];
  const skips = groupSkips(preview.skipped ?? []);
  const days = preview.days ?? 0;
  return (
    <div className="space-y-3 text-sm">
      <p className="tabular-nums">
        {days > 0 ? L("App::BulkExcuse:WillExcuse", days, preview.people ?? 0) : L("App::BulkExcuse:NothingToExcuse")}
      </p>
      {skips.length > 0 ? (
        <div className="space-y-1">
          <p className="text-muted-foreground tabular-nums">
            {L("App::BulkExcuse:Skipped", skips.reduce((sum, group) => sum + group.items.length, 0))}
          </p>
          {skips.map((group) => (
            <Collapsible key={group.reason} className="rounded-xl border">
              <CollapsibleTrigger className="group flex w-full items-center gap-2 px-3 py-2 text-left focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none">
                <ChevronRight width={14} height={14} className="transition-transform group-data-[state=open]:rotate-90" />
                <span>{L(SKIP_REASON_KEYS[group.reason])}</span>
                <span className="ml-auto text-muted-foreground tabular-nums">{group.items.length}</span>
              </CollapsibleTrigger>
              <CollapsibleContent className="max-h-48 overflow-y-auto px-3 pb-2">
                <SkipTable rows={group.items} />
              </CollapsibleContent>
            </Collapsible>
          ))}
        </div>
      ) : null}
      {errors.length > 0 ? (
        <div className="space-y-2">
          <p className="text-destructive tabular-nums">{L("App::BulkExcuse:Errors", errors.length)}</p>
          <div className="max-h-64 overflow-y-auto rounded-xl border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{L("App::BulkExcuse:Row")}</TableHead>
                  <TableHead>{L("App::BulkExcuse:Account")}</TableHead>
                  <TableHead>{L("App::BulkExcuse:Date")}</TableHead>
                  <TableHead>{L("App::BulkExcuse:Column")}</TableHead>
                  <TableHead>{L("App::BulkExcuse:Message")}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {errors.map((error, index) => (
                  <TableRow key={`${error.row ?? ""}-${error.column ?? ""}-${index}`}>
                    <TableCell className="tabular-nums">{error.row ?? ""}</TableCell>
                    <TableCell>{error.weComAccount ?? ""}</TableCell>
                    <TableCell className="tabular-nums">{error.date?.slice(0, 10) ?? ""}</TableCell>
                    <TableCell>{error.column ?? ""}</TableCell>
                    <TableCell className="whitespace-normal">{error.message}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        </div>
      ) : null}
    </div>
  );
}

function SkipTable({ rows }: { rows: SkipDto[] }) {
  const L = useLocalization();
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{L("App::BulkExcuse:Row")}</TableHead>
          <TableHead>{L("App::BulkExcuse:Account")}</TableHead>
          <TableHead>{L("App::BulkExcuse:Date")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {rows.map((row, index) => (
          <TableRow key={`${row.row}-${index}`}>
            <TableCell className="tabular-nums">{row.row}</TableCell>
            <TableCell>{row.weComAccount ?? ""}</TableCell>
            <TableCell className="tabular-nums">{row.date?.slice(0, 10) ?? ""}</TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}

/** 入口是否显示：两块里至少能看到一块。 */
export function useCanBulkExcuse(): boolean {
  const can = usePermissionChecker();
  return can(AttendancePermissions.Calculation.Default) || can(AttendancePermissions.Corrections.Create);
}
