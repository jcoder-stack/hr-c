import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useMemo, useState } from "react";
import { toDepartmentTreeSelectNodes } from "@/components/attendance/department-tree";
import { exportUrl } from "@/components/attendance/download";
import {
  useAttendanceGroupOptions,
  useDepartmentNodes,
} from "@/components/attendance/lookups";
import { MultiCombobox } from "@/components/combobox/multi-combobox";
import { TreeMultiSelect } from "@/components/tree/tree-select";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";

export interface ExportSummariesDialogProps {
  code: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

export function ExportSummariesDialog(props: ExportSummariesDialogProps) {
  const L = useLocalization();
  const departments = useDepartmentNodes();
  const groups = useAttendanceGroupOptions();
  const [departmentIds, setDepartmentIds] = useState<string[]>([]);
  const [includeSubDepartments, setIncludeSubDepartments] = useState(true);
  const [attendanceGroupIds, setAttendanceGroupIds] = useState<string[]>([]);
  const [format, setFormat] = useState<"xlsx" | "csv">("xlsx");

  const departmentNodes = useMemo(() => toDepartmentTreeSelectNodes(departments), [departments]);

  const href = exportUrl("period", props.code, {
    format,
    departmentIds,
    includeSubDepartments,
    attendanceGroupIds,
  });

  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::ExportSummariesDialogTitle")}</DialogTitle>
        </DialogHeader>

        <div className="space-y-4">
          <div className="space-y-2">
            <Label>{L("App::ExportDepartments")}</Label>
            <TreeMultiSelect
              nodes={departmentNodes}
              values={departmentIds}
              onChange={setDepartmentIds}
              placeholder={L("App::ExportDepartmentsAll")}
              emptyText={L("App::ExportDepartmentsEmpty")}
            />
          </div>

          <div className="flex items-center gap-2">
            <Switch
              id="export-include-sub-departments"
              checked={includeSubDepartments}
              onCheckedChange={setIncludeSubDepartments}
            />
            <Label htmlFor="export-include-sub-departments" className="font-normal">
              {L("App::SummaryIncludeSubDepartments")}
            </Label>
          </div>

          <div className="space-y-2">
            <Label>{L("App::ExportAttendanceGroup")}</Label>
            <MultiCombobox
              values={attendanceGroupIds}
              onChange={setAttendanceGroupIds}
              options={groups}
              placeholder={L("App::ExportAttendanceGroupAll")}
            />
          </div>

          <div className="space-y-2">
            <Label htmlFor="export-format">{L("App::ExportFormat")}</Label>
            <Select value={format} onValueChange={(value) => setFormat(value as "xlsx" | "csv")}>
              <SelectTrigger id="export-format" className="w-full">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="xlsx">xlsx</SelectItem>
                <SelectItem value="csv">csv</SelectItem>
              </SelectContent>
            </Select>
          </div>
        </div>

        <DialogFooter>
          <Button type="button" variant="ghost" onClick={() => props.onOpenChange(false)}>
            {L("Form:Cancel")}
          </Button>
          {/* 下载仍走原生链接：文件名由 2xx 响应的 content-disposition 决定，
           *  错误响应体没有这个头，浏览器会正常显示错误而不是存成一个空文件。 */}
          <Button asChild onClick={() => props.onOpenChange(false)}>
            <a href={href}>{L("App::ExportStart")}</a>
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
