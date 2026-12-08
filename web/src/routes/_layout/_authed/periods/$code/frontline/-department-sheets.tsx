import { useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Download, Plus, Trash2 } from "lucide-react";
import { useEffect, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendancePeriodsCodeDepartmentSheetsQueryKey,
  useDeleteApiAttendanceDepartmentSheetsId,
  useGetApiAttendancePeriodsCodeDepartmentSheets,
  usePostApiAttendanceDepartmentSheets,
  usePutApiAttendanceDepartmentSheetsId,
  usePutApiAttendancePeriodsCodeDepartmentSheetsSources,
} from "@/api/endpoints/department-sheet/department-sheet";
import type {
  JcStackAttendanceSettlementDepartmentSheetDto as SheetDto,
  JcStackAttendanceSettlementDepartmentSheetSourceDto as SourceDto,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { departmentSheetsExportUrl } from "@/components/attendance/download";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";

const NO_TARGET = "none";

type SourceDraft = { departmentSheetId: string | null; blockTitle: string; sortOrder: string };
type SheetDraft = { name: string; title: string; sortOrder: string };

const sourceKey = (s: SourceDto) => `${s.fileName ?? ""}\u0000${s.sheetName ?? ""}`;
const toSourceDraft = (s: SourceDto): SourceDraft => ({
  departmentSheetId: s.departmentSheetId ?? null,
  blockTitle: s.blockTitle ?? "",
  sortOrder: String(s.sortOrder ?? 0),
});
const toSheetDraft = (s: SheetDto): SheetDraft => ({ name: s.name ?? "", title: s.title ?? "", sortOrder: String(s.sortOrder ?? 0) });
const toOrder = (text: string) => (Number.isFinite(Number(text)) ? Math.trunc(Number(text)) : 0);

export function DepartmentSheetsPanel(props: { code: string; compareItems: number; open: boolean; onOpenChange: (open: boolean) => void }) {
  const { code, compareItems, open, onOpenChange } = props;
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const canEdit = usePermission(AttendancePermissions.Periods.Export);
  const setup = useGetApiAttendancePeriodsCodeDepartmentSheets(code, { query: { enabled: open } });
  const assign = usePutApiAttendancePeriodsCodeDepartmentSheetsSources();
  const createSheet = usePostApiAttendanceDepartmentSheets();
  const updateSheet = usePutApiAttendanceDepartmentSheetsId();
  const deleteSheet = useDeleteApiAttendanceDepartmentSheetsId();

  const [unchecked, setUnchecked] = useState<ReadonlySet<string>>(new Set());
  const [sources, setSources] = useState<Record<string, SourceDraft>>({});
  const [sheets, setSheets] = useState<Record<string, SheetDraft>>({});
  const [adding, setAdding] = useState<SheetDraft>({ name: "", title: "", sortOrder: "" });

  const data = setup.data;
  // 服务端的数回来（保存后、重新打开）就以它为准，丢掉没保存的改动
  useEffect(() => {
    if (!data) return;
    setSources(Object.fromEntries((data.sources ?? []).map((s) => [sourceKey(s), toSourceDraft(s)])));
    setSheets(Object.fromEntries((data.sheets ?? []).map((s) => [s.id ?? "", toSheetDraft(s)])));
  }, [data]);

  const refresh = () => queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeDepartmentSheetsQueryKey(code) });
  const run = async (action: () => Promise<unknown>, done: string) => {
    try {
      await action();
      toast.success(L(done));
      await refresh();
    } catch (error) {
      showError(error);
    }
  };

  const plans = data?.plans ?? [];
  const selected = plans.map((p) => p.name ?? "").filter((name) => !unchecked.has(name));
  const busy = assign.isPending || createSheet.isPending || updateSheet.isPending || deleteSheet.isPending;
  const sheetOptions = data?.sheets ?? [];

  const saveSources = () =>
    run(
      () =>
        assign.mutateAsync({
          code,
          data: {
            sources: (data?.sources ?? []).map((s) => {
              const draft = sources[sourceKey(s)] ?? toSourceDraft(s);
              return {
                fileName: s.fileName ?? "",
                sheetName: s.sheetName ?? "",
                departmentSheetId: draft.departmentSheetId,
                blockTitle: draft.blockTitle.trim() || null,
                sortOrder: toOrder(draft.sortOrder),
              };
            }),
          },
        }),
      "App::DepartmentSheets:Saved",
    );

  return (
    <Sheet open={open} onOpenChange={onOpenChange}>
      <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-4xl">
        <SheetHeader className="border-b border-border">
          <SheetTitle>{L("App::DepartmentSheets:Title")}</SheetTitle>
          <SheetDescription>{L("App::DepartmentSheets:Description")}</SheetDescription>
        </SheetHeader>
        <div className="flex-1 space-y-6 overflow-y-auto p-4">
          {setup.isPending ? (
            <Skeleton className="h-40 w-full" />
          ) : plans.length === 0 ? (
            <Alert>
              <AlertDescription>{L("App::DepartmentSheets:NoClerkSheets")}</AlertDescription>
            </Alert>
          ) : (
            <section className="space-y-3">
              <h2 className="text-sm font-medium">{L("App::DepartmentSheets:ExportSection")}</h2>
              <ul className="grid gap-2 sm:grid-cols-2">
                {plans.map((plan) => {
                  const name = plan.name ?? "";
                  return (
                    <li key={name}>
                      <label className="flex cursor-pointer items-start gap-2 rounded-md border border-border p-2 text-sm">
                        <Checkbox
                          className="mt-0.5"
                          checked={!unchecked.has(name)}
                          onCheckedChange={(checked) =>
                            setUnchecked((prev) => {
                              const next = new Set(prev);
                              if (checked === true) next.delete(name);
                              else next.add(name);
                              return next;
                            })
                          }
                        />
                        <span className="min-w-0 space-y-0.5">
                          <span className="flex flex-wrap items-center gap-1.5">
                            <span className="truncate">{name}</span>
                            {plan.merged ? null : <StatusBadge status="warning">{L("App::DepartmentSheets:Unmerged")}</StatusBadge>}
                          </span>
                          <span className="block text-xs text-muted-foreground tabular-nums">
                            {L("App::DepartmentSheets:PlanMeta", plan.blocks ?? 0, plan.people ?? 0)}
                          </span>
                        </span>
                      </label>
                    </li>
                  );
                })}
              </ul>
              {canEdit ? (
                <Button
                  disabled={selected.length === 0}
                  onClick={() => window.location.assign(departmentSheetsExportUrl(code, selected.length === plans.length ? [] : selected, compareItems))}
                >
                  <Download width={14} height={14} />
                  {L("App::DepartmentSheets:Export")}
                </Button>
              ) : null}
            </section>
          )}

          {(data?.sources ?? []).length > 0 ? (
            <section className="space-y-3">
              <div className="space-y-1">
                <h2 className="text-sm font-medium">{L("App::DepartmentSheets:SourcesSection")}</h2>
                <p className="text-xs text-muted-foreground">{L("App::DepartmentSheets:SourcesHint")}</p>
              </div>
              <div className="overflow-x-auto rounded-md border border-border">
                <table className="w-full text-sm">
                  <thead className="text-left text-xs text-muted-foreground">
                    <tr className="border-b border-border">
                      <th className="p-2 font-normal">{L("App::DepartmentSheets:ClerkSheet")}</th>
                      <th className="p-2 font-normal">{L("App::DepartmentSheets:Target")}</th>
                      <th className="p-2 font-normal">{L("App::DepartmentSheets:BlockTitle")}</th>
                      <th className="w-20 p-2 font-normal">{L("App::DepartmentSheets:Order")}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {(data?.sources ?? []).map((source) => {
                      const key = sourceKey(source);
                      const draft = sources[key] ?? toSourceDraft(source);
                      const patch = (change: Partial<SourceDraft>) => setSources((prev) => ({ ...prev, [key]: { ...draft, ...change } }));
                      return (
                        <tr key={key} className="border-b border-border last:border-b-0">
                          <td className="p-2 align-top">
                            <div className="break-all">{source.fileName}</div>
                            <div className="flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground">
                              <span>{source.sheetName}</span>
                              <span className="tabular-nums">· {L("App::DepartmentSheets:People", source.people ?? 0)}</span>
                              {source.inherited ? <StatusBadge status="neutral">{L("App::DepartmentSheets:Inherited")}</StatusBadge> : null}
                            </div>
                          </td>
                          <td className="p-2 align-top">
                            <Select
                              disabled={!canEdit}
                              value={draft.departmentSheetId ?? NO_TARGET}
                              onValueChange={(value) => patch({ departmentSheetId: value === NO_TARGET ? null : value })}
                            >
                              <SelectTrigger className="w-40">
                                <SelectValue />
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value={NO_TARGET}>{L("App::DepartmentSheets:NoTarget")}</SelectItem>
                                {sheetOptions.map((sheet) => (
                                  <SelectItem key={sheet.id} value={sheet.id ?? ""}>
                                    {sheet.name}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                          </td>
                          <td className="p-2 align-top">
                            <Input
                              disabled={!canEdit || draft.departmentSheetId === null}
                              maxLength={128}
                              value={draft.blockTitle}
                              placeholder={L("App::DepartmentSheets:BlockTitlePlaceholder")}
                              onChange={(event) => patch({ blockTitle: event.target.value })}
                            />
                          </td>
                          <td className="p-2 align-top">
                            <Input
                              disabled={!canEdit || draft.departmentSheetId === null}
                              inputMode="numeric"
                              value={draft.sortOrder}
                              onChange={(event) => patch({ sortOrder: event.target.value })}
                            />
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
              {canEdit ? (
                <Button variant="outline" disabled={busy} onClick={saveSources}>
                  {L("App::DepartmentSheets:SaveSources")}
                </Button>
              ) : null}
            </section>
          ) : null}

          {canEdit && !setup.isPending ? (
            <section className="space-y-3">
              <h2 className="text-sm font-medium">{L("App::DepartmentSheets:SheetsSection")}</h2>
              <div className="space-y-2">
                {sheetOptions.map((sheet) => {
                  const id = sheet.id ?? "";
                  const draft = sheets[id] ?? toSheetDraft(sheet);
                  const patch = (change: Partial<SheetDraft>) => setSheets((prev) => ({ ...prev, [id]: { ...draft, ...change } }));
                  const changed = draft.name !== (sheet.name ?? "") || draft.title !== (sheet.title ?? "") || toOrder(draft.sortOrder) !== (sheet.sortOrder ?? 0);
                  return (
                    <div key={id} className="flex flex-wrap items-center gap-2">
                      <Input className="w-40" maxLength={31} value={draft.name} aria-label={L("App::DepartmentSheets:SheetName")} onChange={(e) => patch({ name: e.target.value })} />
                      <Input className="min-w-48 flex-1" maxLength={128} value={draft.title} aria-label={L("App::DepartmentSheets:SheetTitle")} onChange={(e) => patch({ title: e.target.value })} />
                      <Input className="w-16" inputMode="numeric" value={draft.sortOrder} aria-label={L("App::DepartmentSheets:Order")} onChange={(e) => patch({ sortOrder: e.target.value })} />
                      <Button
                        variant="outline"
                        disabled={busy || !changed || draft.name.trim() === "" || draft.title.trim() === ""}
                        onClick={() =>
                          run(
                            () => updateSheet.mutateAsync({ id, data: { name: draft.name.trim(), title: draft.title.trim(), sortOrder: toOrder(draft.sortOrder) } }),
                            "App::DepartmentSheets:Saved",
                          )
                        }
                      >
                        {L("App::Save")}
                      </Button>
                      <Button
                        variant="ghost"
                        size="icon"
                        disabled={busy}
                        aria-label={L("App::DepartmentSheets:Delete")}
                        onClick={() => run(() => deleteSheet.mutateAsync({ id }), "App::DepartmentSheets:Deleted")}
                      >
                        <Trash2 width={14} height={14} />
                      </Button>
                    </div>
                  );
                })}
                <div className="flex flex-wrap items-center gap-2">
                  <Input className="w-40" maxLength={31} value={adding.name} placeholder={L("App::DepartmentSheets:SheetName")} onChange={(e) => setAdding({ ...adding, name: e.target.value })} />
                  <Input
                    className="min-w-48 flex-1"
                    maxLength={128}
                    value={adding.title}
                    placeholder={L("App::DepartmentSheets:SheetTitle")}
                    onChange={(e) => setAdding({ ...adding, title: e.target.value })}
                  />
                  <Input className="w-16" inputMode="numeric" value={adding.sortOrder} placeholder={L("App::DepartmentSheets:Order")} onChange={(e) => setAdding({ ...adding, sortOrder: e.target.value })} />
                  <Button
                    variant="outline"
                    disabled={busy || adding.name.trim() === "" || adding.title.trim() === ""}
                    onClick={() =>
                      run(async () => {
                        await createSheet.mutateAsync({
                          data: { name: adding.name.trim(), title: adding.title.trim(), sortOrder: adding.sortOrder.trim() === "" ? sheetOptions.length + 1 : toOrder(adding.sortOrder) },
                        });
                        setAdding({ name: "", title: "", sortOrder: "" });
                      }, "App::DepartmentSheets:Saved")
                    }
                  >
                    <Plus width={14} height={14} />
                    {L("App::DepartmentSheets:Add")}
                  </Button>
                </div>
              </div>
            </section>
          ) : null}
        </div>
      </SheetContent>
    </Sheet>
  );
}
