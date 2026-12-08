import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { ChevronRight, Download, Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import {
  useGetApiAttendancePeriodsCodeBulkMakeupSummary,
  usePostApiAttendancePeriodsCodeBulkMakeupImport,
  usePostApiAttendancePeriodsCodeBulkMakeupPreview,
} from "@/api/endpoints/bulk-makeup/bulk-makeup";
import type {
  JcStackAttendanceCorrectionBulkMakeupCategory as Category,
  JcStackAttendanceCorrectionBulkMakeupPreviewDto as PreviewDto,
  JcStackAttendanceCorrectionBulkMakeupSkipDto as SkipDto,
} from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useAttendanceGroupOptions } from "@/components/attendance/lookups";
import { MultiCombobox } from "@/components/combobox/multi-combobox";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { AttendancePermissions } from "@/permissions";
import {
  BULK_MAKEUP_CATEGORIES,
  BULK_MAKEUP_CATEGORY,
  bulkMakeupExportUrl,
  canImport,
  CATEGORY_KEYS,
  exportCategories,
  groupSkips,
  invalidateAfterBulkMakeup,
  SKIP_REASON_KEYS,
} from "@/routes/_layout/_authed/periods/$code/-bulk-makeup";

export interface BulkMakeupDialogProps {
  code: string;
  onClose: () => void;
  /** 从企微无打卡记录页打开：只导出那一类，不显示分类勾选。 */
  lockedToWeComNoRecord?: boolean;
}

/** 导出与导入在同一个对话框里：没有导出权限或补卡权限的那一块整块不显示。 */
export function BulkMakeupDialog(props: BulkMakeupDialogProps) {
  const L = useLocalization();
  const [busy, setBusy] = useState(false);
  return (
    <Dialog open onOpenChange={(open) => (open || busy ? undefined : props.onClose())}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{L("App::BulkMakeup:Title")}</DialogTitle>
          <DialogDescription>{L("App::BulkMakeup:Description")}</DialogDescription>
        </DialogHeader>
        <PermissionGuard policy={AttendancePermissions.Calculation.Default}>
          <BulkMakeupExportBlock code={props.code} locked={props.lockedToWeComNoRecord ?? false} />
        </PermissionGuard>
        <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
          <BulkMakeupImportBlock code={props.code} busy={busy} setBusy={setBusy} onDone={props.onClose} />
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

/** 导出缺卡待填表。给了 `attendanceGroupIds` 就由外面选考勤组（核算异常按类型导出），这里不再摆选择框。 */
export function BulkMakeupExportBlock(props: { code: string; locked: boolean; attendanceGroupIds?: string[] }) {
  const L = useLocalization();
  const summary = useGetApiAttendancePeriodsCodeBulkMakeupSummary(props.code).data;
  const groups = useAttendanceGroupOptions();
  const [selected, setSelected] = useState<Category[]>([...BULK_MAKEUP_CATEGORIES]);
  const [ownGroupIds, setOwnGroupIds] = useState<string[]>([]);
  const attendanceGroupIds = props.attendanceGroupIds ?? ownGroupIds;
  const href = bulkMakeupExportUrl(props.code, exportCategories(props.locked, selected), attendanceGroupIds);
  const count = (category: Category) => {
    const item = summary?.categories?.find((entry) => entry.category === category);
    return item ? L("App::BulkMakeup:CategoryCount", item.people ?? 0, item.days ?? 0) : null;
  };
  const noAccount = summary?.noAccountPeople ?? 0;

  return (
    <section className="space-y-3">
      <h2 className="text-sm font-medium">{L("App::BulkMakeup:Export")}</h2>
      {props.locked ? (
        <p className="text-sm">
          {L(CATEGORY_KEYS[BULK_MAKEUP_CATEGORY.WeComNoRecord])}
          <span className="ml-2 text-muted-foreground tabular-nums">{count(BULK_MAKEUP_CATEGORY.WeComNoRecord)}</span>
        </p>
      ) : (
        <fieldset className="space-y-2">
          <legend className="mb-2 text-sm text-muted-foreground">{L("App::BulkMakeup:Categories")}</legend>
          {BULK_MAKEUP_CATEGORIES.map((category) => (
            <div key={category} className="flex items-center gap-2 text-sm">
              <Checkbox
                id={`bulk-makeup-category-${category}`}
                checked={selected.includes(category)}
                onCheckedChange={(checked) =>
                  setSelected((current) =>
                    checked === true ? [...current, category] : current.filter((value) => value !== category),
                  )
                }
              />
              <Label htmlFor={`bulk-makeup-category-${category}`} className="font-normal">
                {L(CATEGORY_KEYS[category])}
              </Label>
              <span className="text-muted-foreground tabular-nums">{count(category)}</span>
            </div>
          ))}
        </fieldset>
      )}
      {noAccount > 0 ? (
        <p className="text-sm text-muted-foreground">{L("App::BulkMakeup:NoAccount", noAccount)}</p>
      ) : null}
      {props.attendanceGroupIds ? null : (
        <div className="space-y-2">
          <Label>{L("App::BulkMakeup:AttendanceGroups")}</Label>
          <MultiCombobox
            values={ownGroupIds}
            onChange={setOwnGroupIds}
            options={groups}
            placeholder={L("App::BulkMakeup:AttendanceGroupsAll")}
          />
        </div>
      )}
      {/* 下载走原生链接：文件名由 2xx 响应的 content-disposition 决定，错误响应会照常在新页显示 */}
      {href ? (
        <Button asChild variant="outline">
          <a href={href}>
            <Download width={14} height={14} />
            {L("App::BulkMakeup:ExportSheet")}
          </a>
        </Button>
      ) : (
        <Button type="button" variant="outline" disabled>
          <Download width={14} height={14} />
          {L("App::BulkMakeup:ExportSheet")}
        </Button>
      )}
    </section>
  );
}

export function BulkMakeupImportBlock(props: { code: string; busy: boolean; setBusy: (busy: boolean) => void; onDone: () => void }) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { mutateAsync: previewAsync } = usePostApiAttendancePeriodsCodeBulkMakeupPreview();
  const { mutateAsync: importAsync } = usePostApiAttendancePeriodsCodeBulkMakeupImport();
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
      toast.success(L("App::BulkMakeup:Imported", result.cards ?? 0, result.people ?? 0));
      await invalidateAfterBulkMakeup(queryClient, props.code);
      props.onDone();
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="space-y-3 border-t pt-4">
      <h2 className="text-sm font-medium">{L("App::BulkMakeup:Import")}</h2>
      <div className="space-y-2">
        <Label htmlFor="bulk-makeup-file">{L("App::ImportFile")}</Label>
        <Input
          id="bulk-makeup-file"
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
            {L("App::BulkMakeup:ImportConfirm")}
          </Button>
        ) : (
          <Button type="button" disabled={busy} onClick={() => void runPreview()}>
            {busy ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
            {L("App::BulkMakeup:Preview")}
          </Button>
        )
      ) : null}
    </section>
  );
}

function PreviewResult({ preview }: { preview: PreviewDto }) {
  const L = useLocalization();
  const errors = preview.errors ?? [];
  const skips = groupSkips(preview.skipped ?? []);
  const cards = preview.cards ?? 0;
  return (
    <div className="space-y-3 text-sm">
      <p className="tabular-nums">
        {cards > 0
          ? L("App::BulkMakeup:WillAdd", cards, preview.people ?? 0, preview.days ?? 0)
          : L("App::BulkMakeup:NothingToAdd")}
      </p>
      {skips.length > 0 ? (
        <div className="space-y-1">
          <p className="text-muted-foreground tabular-nums">
            {L("App::BulkMakeup:Skipped", skips.reduce((sum, group) => sum + group.items.length, 0))}
          </p>
          {skips.map((group) => (
            <Collapsible key={group.reason} className="rounded-xl border">
              <CollapsibleTrigger className="group flex w-full items-center gap-2 px-3 py-2 text-left focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none">
                <ChevronRight width={14} height={14} className="transition-transform group-data-[state=open]:rotate-90" />
                <span>{L(SKIP_REASON_KEYS[group.reason])}</span>
                <span className="ml-auto text-muted-foreground tabular-nums">{group.items.length}</span>
              </CollapsibleTrigger>
              <CollapsibleContent className="max-h-48 overflow-y-auto px-3 pb-2">
                <RowTable rows={group.items} />
              </CollapsibleContent>
            </Collapsible>
          ))}
        </div>
      ) : null}
      {errors.length > 0 ? (
        <div className="space-y-2">
          <p className="text-destructive tabular-nums">{L("App::BulkMakeup:Errors", errors.length)}</p>
          <div className="max-h-64 overflow-y-auto rounded-xl border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{L("App::BulkMakeup:Row")}</TableHead>
                  <TableHead>{L("App::BulkMakeup:Account")}</TableHead>
                  <TableHead>{L("App::BulkMakeup:Date")}</TableHead>
                  <TableHead>{L("App::BulkMakeup:Column")}</TableHead>
                  <TableHead>{L("App::BulkMakeup:Message")}</TableHead>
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

function RowTable({ rows }: { rows: SkipDto[] }) {
  const L = useLocalization();
  return (
    <Table>
      <TableHeader>
        <TableRow>
          <TableHead>{L("App::BulkMakeup:Row")}</TableHead>
          <TableHead>{L("App::BulkMakeup:Account")}</TableHead>
          <TableHead>{L("App::BulkMakeup:Date")}</TableHead>
          <TableHead>{L("App::BulkMakeup:Column")}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {rows.map((row, index) => (
          <TableRow key={`${row.row}-${row.column ?? ""}-${index}`}>
            <TableCell className="tabular-nums">{row.row}</TableCell>
            <TableCell>{row.weComAccount ?? ""}</TableCell>
            <TableCell className="tabular-nums">{row.date?.slice(0, 10) ?? ""}</TableCell>
            <TableCell>{row.column ?? ""}</TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}

/** 入口是否显示：两块里至少能看到一块。 */
export function useCanBulkMakeup(): boolean {
  const can = usePermissionChecker();
  return can(AttendancePermissions.Calculation.Default) || can(AttendancePermissions.Corrections.Create);
}
