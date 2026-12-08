import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { Plus, Trash2 } from "lucide-react";
import { useEffect, useState } from "react";
import {
  getGetApiAttendanceImportMappingsLeaveTypesQueryKey,
  useGetApiAttendanceImportMappingsLeaveTypes,
  usePutApiAttendanceImportMappingsLeaveTypes,
} from "@/api/endpoints/import-mapping/import-mapping";
import { requirePermission } from "@/auth";
import { Button } from "@/components/ui/button";
import { FieldError } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { AttendancePermissions } from "@/permissions";
import {
  EMPTY_MAPPING_ROW,
  type MappingRow,
  toLeaveTypeMap,
} from "@/routes/_layout/_authed/import-mappings/-mapping-rows";
import {
  enumOptions,
  LEAVE_TYPE_KEYS,
} from "@/routes/_layout/_authed/request-policies/-request-policy-form";

export const Route = createFileRoute("/_layout/_authed/import-mappings/")({
  beforeLoad: requirePermission(AttendancePermissions.Settings.Default),
  component: ImportMappingsPage,
});

/**
 * 映射表是一张整体保存的字典（键为企微原文），没有逐条 CRUD 端点，
 * 所以不走 createCrudService，直接用 GET/PUT 两个 hook。
 * 权限跟后端 ImportMappingAppService 走：读要考勤设置，保存要考勤设置的更新权限，与导入权限无关。
 */
function ImportMappingsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const queryClient = useQueryClient();
  const { data, isPending } = useGetApiAttendanceImportMappingsLeaveTypes();
  const save = usePutApiAttendanceImportMappingsLeaveTypes();
  const [rows, setRows] = useState<MappingRow[]>([]);
  const [missingLeaveType, setMissingLeaveType] = useState<number[]>([]);

  // 服务端数据到达前 rows 为空；到达后灌入一次，之后由本地编辑接管
  useEffect(() => {
    if (!data?.map) return;
    setRows(Object.entries(data.map).map(([text, leaveType]) => ({ text, leaveType: String(leaveType) })));
  }, [data]);

  const update = (index: number, patch: Partial<MappingRow>) => {
    setRows((current) => current.map((row, i) => (i === index ? { ...row, ...patch } : row)));
    if (patch.leaveType) setMissingLeaveType((current) => current.filter((i) => i !== index));
  };

  const remove = (index: number) => {
    setRows((current) => current.filter((_, i) => i !== index));
    // 行按位置标识，删掉一行后后面的下标都要前移
    setMissingLeaveType((current) =>
      current.filter((i) => i !== index).map((i) => (i > index ? i - 1 : i)),
    );
  };

  const submit = async () => {
    const { map, missingLeaveType: missing } = toLeaveTypeMap(rows);
    setMissingLeaveType(missing);
    if (missing.length > 0) return;
    await save.mutateAsync({ data: { map } });
    await queryClient.invalidateQueries({
      queryKey: getGetApiAttendanceImportMappingsLeaveTypesQueryKey(),
    });
  };

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::ImportMappings")}</h1>
      <p className="text-sm text-muted-foreground">{L("App::ImportMappingsHint")}</p>

      {can(AttendancePermissions.Settings.Update) ? (
        <div className="divide-y rounded-lg border bg-card">
          <div className="space-y-3 p-4">
            {rows.map((row, index) => (
              // 键是企微原文，编辑中可能重复或为空，位置才是行的身份
              <div key={`mapping-${index}`} className="space-y-2">
                <div className="flex items-end gap-3">
                  <div className="flex-1 space-y-2">
                    <Label htmlFor={`mapping-text-${index}`}>{L("App::WeComLeaveTypeText")}</Label>
                    <Input
                      id={`mapping-text-${index}`}
                      value={row.text}
                      onChange={(event) => update(index, { text: event.target.value })}
                    />
                  </div>
                  <div className="flex-1 space-y-2">
                    <Label htmlFor={`mapping-type-${index}`}>{L("App::MappedLeaveType")}</Label>
                    <Select
                      value={row.leaveType}
                      onValueChange={(leaveType) => update(index, { leaveType })}
                    >
                      <SelectTrigger
                        id={`mapping-type-${index}`}
                        className="w-full"
                        aria-invalid={missingLeaveType.includes(index) || undefined}
                      >
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        {enumOptions(LEAVE_TYPE_KEYS, L).map((option) => (
                          <SelectItem key={option.value} value={option.value}>
                            {option.label}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                  </div>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    aria-label={L("App::RemoveMapping")}
                    onClick={() => remove(index)}
                  >
                    <Trash2 className="size-4" />
                  </Button>
                </div>
                {missingLeaveType.includes(index) ? (
                  <FieldError>{L("App::LeaveTypeRequired")}</FieldError>
                ) : null}
              </div>
            ))}

            <Button
              type="button"
              variant="outline"
              onClick={() => setRows((current) => [...current, EMPTY_MAPPING_ROW])}
            >
              <Plus className="size-3.5" />
              {L("App::AddMapping")}
            </Button>
          </div>

          <div className="flex justify-end p-4">
            <Button type="button" onClick={submit} disabled={isPending || save.isPending}>
              {L("App::Save")}
            </Button>
          </div>
        </div>
      ) : (
        <ReadonlyMappings rows={rows} />
      )}
    </section>
  );
}

function ReadonlyMappings(props: { rows: MappingRow[] }) {
  const L = useLocalization();
  const labels = new Map(enumOptions(LEAVE_TYPE_KEYS, L).map((o) => [o.value, o.label]));
  return (
    <div className="rounded-lg border bg-card p-4">
      {props.rows.length === 0 ? (
        <p className="text-sm text-muted-foreground">{L("App::ImportMappingsEmpty")}</p>
      ) : (
        <dl className="grid grid-cols-2 gap-x-3 gap-y-2 text-sm">
          <dt className="font-medium">{L("App::WeComLeaveTypeText")}</dt>
          <dd className="font-medium">{L("App::MappedLeaveType")}</dd>
          {props.rows.map((row) => (
            <div key={row.text} className="contents">
              <dt>{row.text}</dt>
              <dd>{labels.get(row.leaveType) ?? row.leaveType}</dd>
            </div>
          ))}
        </dl>
      )}
    </div>
  );
}
