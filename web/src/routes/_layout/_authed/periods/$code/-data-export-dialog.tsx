import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { Download } from "lucide-react";
import { useMemo } from "react";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { readCompareItems } from "@/routes/_layout/_authed/reconcile/-frontline";
import {
  DATA_EXPORT_GROUPS,
  type DataExportPeriod,
  dataExportRows,
} from "@/routes/_layout/_authed/periods/$code/-data-export";

export interface DataExportDialogProps extends Omit<DataExportPeriod, "compareItems"> {
  onClose: () => void;
  /** 「选项」：月报先选部门、考勤组与格式，核算异常先选类型与考勤组。 */
  onOptions: (options: "period" | "issues") => void;
}

/** 本周期能导出的东西都列在这里，每行一个不加筛选的下载链接。打开时不发请求，只拼链接。 */
export function DataExportDialog(props: DataExportDialogProps) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const { code, dateFrom, dateTo } = props;
  const rows = useMemo(
    () => dataExportRows(can, { code, dateFrom, dateTo, compareItems: readCompareItems() }),
    [can, code, dateFrom, dateTo],
  );
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : props.onClose())}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{L("App::DataExport:Title")}</DialogTitle>
          <DialogDescription>{L("App::DataExport:Description")}</DialogDescription>
        </DialogHeader>
        <div className="space-y-5">
          {DATA_EXPORT_GROUPS.map((group) => {
            const groupRows = rows.filter((row) => row.group === group);
            if (groupRows.length === 0) return null;
            return (
              <section key={group} className="space-y-2">
                <h3 className="text-sm font-medium text-muted-foreground">{L(`App::DataExport:Group:${group}`)}</h3>
                <ul className="divide-y rounded-md border">
                  {groupRows.map((row) => (
                    <li key={row.key} className="flex items-center justify-between gap-4 px-3 py-2">
                      <div className="min-w-0">
                        <div className="text-sm font-medium">{L(`App::DataExport:Row:${row.key}`)}</div>
                        <div className="text-xs text-muted-foreground">{L(`App::DataExport:Row:${row.key}:Hint`)}</div>
                      </div>
                      <div className="flex shrink-0 items-center gap-2">
                        {row.options ? (
                          <Button type="button" variant="ghost" size="sm" onClick={() => props.onOptions(row.options!)}>
                            {L("App::DataExport:Options")}
                          </Button>
                        ) : null}
                        <Button asChild variant="outline" size="sm">
                          {/* 不带 download：文件名由 2xx 响应的 content-disposition 决定，
                           *  错误响应体没有这个头，浏览器会正常显示错误而不是存成叫 "export" 的文件。 */}
                          <a href={row.href}>
                            <Download width={14} height={14} />
                            {L("App::DataExport:Download")}
                          </a>
                        </Button>
                      </div>
                    </li>
                  ))}
                </ul>
              </section>
            );
          })}
        </div>
      </DialogContent>
    </Dialog>
  );
}
