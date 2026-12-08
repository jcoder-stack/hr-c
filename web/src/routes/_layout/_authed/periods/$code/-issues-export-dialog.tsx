import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { Download } from "lucide-react";
import { useMemo, useState } from "react";
import { useAttendanceGroupOptions } from "@/components/attendance/lookups";
import { MultiCombobox } from "@/components/combobox/multi-combobox";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import { BulkExcuseExportBlock, BulkExcuseImportBlock } from "@/routes/_layout/_authed/periods/$code/-bulk-excuse-dialog";
import { BulkMakeupExportBlock, BulkMakeupImportBlock } from "@/routes/_layout/_authed/periods/$code/-bulk-makeup-dialog";
import { type IssueExportType, issueExportTargets } from "@/routes/_layout/_authed/periods/$code/-data-export";

export interface IssuesExportDialogProps {
  code: string;
  onClose: () => void;
}

/** 核算异常按类型导出：选的类型决定下载哪份文件。旷工、缺卡下的是处理表，填好后就在这里导回。 */
export function IssuesExportDialog(props: IssuesExportDialogProps) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const groups = useAttendanceGroupOptions();
  const [attendanceGroupIds, setAttendanceGroupIds] = useState<string[]>([]);
  const targets = useMemo(() => issueExportTargets(can, props.code, attendanceGroupIds), [can, props.code, attendanceGroupIds]);
  const [type, setType] = useState<IssueExportType | undefined>(undefined);
  const target = targets.find((item) => item.type === type) ?? targets[0];
  const [busy, setBusy] = useState(false);

  return (
    <Dialog open onOpenChange={(open) => (open || busy ? undefined : props.onClose())}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{L("App::IssuesExport:Title")}</DialogTitle>
          <DialogDescription>{L("App::IssuesExport:Description")}</DialogDescription>
        </DialogHeader>
        <div className="space-y-2">
          <Label>{L("App::IssuesExport:Type")}</Label>
          <ToggleGroup
            type="single"
            variant="outline"
            className="flex-wrap justify-start"
            value={target?.type ?? ""}
            onValueChange={(value) => (value ? setType(value as IssueExportType) : undefined)}
            disabled={busy}
          >
            {targets.map((item) => (
              <ToggleGroupItem key={item.type} value={item.type} className="px-3">
                {L(`App::IssuesExport:Type:${item.type}`)}
              </ToggleGroupItem>
            ))}
          </ToggleGroup>
          {target ? (
            <p className="text-sm text-muted-foreground">
              {L(target.imports ? `App::IssuesExport:File:${target.imports}` : "App::IssuesExport:File:analysis")}
            </p>
          ) : null}
        </div>
        <div className="space-y-2">
          <Label>{L("App::BulkExcuse:AttendanceGroups")}</Label>
          <MultiCombobox
            values={attendanceGroupIds}
            onChange={setAttendanceGroupIds}
            options={groups}
            placeholder={L("App::BulkExcuse:AttendanceGroupsAll")}
          />
        </div>
        {target?.imports === "bulk-excuse" ? (
          <>
            <BulkExcuseExportBlock code={props.code} attendanceGroupIds={attendanceGroupIds} />
            <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
              <BulkExcuseImportBlock code={props.code} busy={busy} setBusy={setBusy} onDone={props.onClose} />
            </PermissionGuard>
          </>
        ) : target?.imports === "bulk-makeup" ? (
          <>
            <BulkMakeupExportBlock code={props.code} locked={false} attendanceGroupIds={attendanceGroupIds} />
            <PermissionGuard policy={AttendancePermissions.Corrections.Create}>
              <BulkMakeupImportBlock code={props.code} busy={busy} setBusy={setBusy} onDone={props.onClose} />
            </PermissionGuard>
          </>
        ) : target ? (
          // 下载走原生链接：文件名由 2xx 响应的 content-disposition 决定，错误响应会照常在新页显示
          <Button asChild variant="outline" className="self-start">
            <a href={target.href}>
              <Download width={14} height={14} />
              {L("App::DataExport:Download")}
            </a>
          </Button>
        ) : null}
        <DialogFooter>
          <Button type="button" variant="ghost" disabled={busy} onClick={props.onClose}>
            {L("Form:Cancel")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
