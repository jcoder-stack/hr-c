import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useStore } from "@tanstack/react-form";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { RefreshCw } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  deleteApiAttendanceRuleMappingsId,
  getGetApiAttendanceRuleMappingsQueryKey,
  getGetApiAttendanceRuleMappingsUnregisteredQueryKey,
  postApiAttendanceRuleMappings,
  putApiAttendanceRuleMappingsId,
  useDeleteApiAttendanceRuleMappingsId,
  useGetApiAttendanceRuleMappings,
  useGetApiAttendanceRuleMappingsUnregistered,
  usePostApiAttendanceRuleMappings,
  usePostApiAttendanceRuleMappingsRegenerateAll,
  usePutApiAttendanceRuleMappingsId,
} from "@/api/endpoints/rule-group-mapping/rule-group-mapping";
import type {
  JcStackAttendancePolicyRuleGroupMappingDto as RuleMappingDto,
  JcStackAttendancePolicySkippedPeriodDto as SkippedPeriodDto,
  JcStackAttendancePolicyUnregisteredRuleNameDto as UnregisteredRuleDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { createAbpColumns, dateOnly } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useAttendanceGroupOptions } from "@/components/attendance/lookups";
import { tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { AttendancePermissions } from "@/permissions";
import {
  createRuleMappingSchema,
  EMPTY_VALUES,
  IGNORE_TARGET,
  matchesFullNameOnly,
  pageMappings,
  toCreateInput,
  toUpdateInput,
  toValues,
  unregisteredRange,
} from "@/routes/_layout/_authed/rule-mappings/-rule-mappings";
import { StartDateSection } from "@/routes/_layout/_authed/rule-mappings/-start-date-section";
import { UnregisteredSection } from "@/routes/_layout/_authed/rule-mappings/-unregistered-section";

export const Route = createFileRoute("/_layout/_authed/rule-mappings/")({
  beforeLoad: requirePermission(AttendancePermissions.RuleMappings.Default),
  // 「今天」在 loader 里按租户时区算好：渲染期取会让 SSR 与浏览器各算各的
  loader: ({ context }) => ({ today: todayIso(tenantTimeZone(context.appState.config)) }),
  component: RuleMappingsPage,
});

function useRuleMappingList(params: ListParams) {
  const query = useGetApiAttendanceRuleMappings();
  const { Filter, Sorting, SkipCount, MaxResultCount } = params;
  const data = useMemo(
    () => pageMappings(query.data?.items ?? [], { Filter, Sorting, SkipCount, MaxResultCount }),
    [query.data, Filter, Sorting, SkipCount, MaxResultCount],
  );
  return { ...query, data };
}

/**
 * 每次改动之后都要做的两件事：未登记名单跟着变（刚登记的名字要从上面消失，刚删掉的可能回来），
 * 以及把没能排上重算的周期告诉 HR。对应表列表本身的失效由 `useAbpTable`/`useAbpSheet` 负责。
 */
function useAfterChange() {
  const L = useLocalization();
  const queryClient = useQueryClient();
  return useCallback(
    (skipped: SkippedPeriodDto[] | null | undefined) => {
      void queryClient.invalidateQueries({
        queryKey: getGetApiAttendanceRuleMappingsUnregisteredQueryKey(),
      });
      if (skipped?.length)
        toast.warning(L("App::ConfigImpactSkipped"), {
          description: skipped.map((p) => p.periodCode).join("、"),
        });
    },
    [L, queryClient],
  );
}

function useCreateRuleMapping(options?: Parameters<typeof usePostApiAttendanceRuleMappings>[0]) {
  const afterChange = useAfterChange();
  return usePostApiAttendanceRuleMappings({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ data }) => {
        const saved = await postApiAttendanceRuleMappings(data);
        afterChange(saved.recalculationSkipped);
        return saved;
      },
    },
  });
}

function useUpdateRuleMapping(options?: Parameters<typeof usePutApiAttendanceRuleMappingsId>[0]) {
  const afterChange = useAfterChange();
  return usePutApiAttendanceRuleMappingsId({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ id, data }) => {
        const saved = await putApiAttendanceRuleMappingsId(id, data);
        afterChange(saved.recalculationSkipped);
        return saved;
      },
    },
  });
}

function useDeleteRuleMapping(options?: Parameters<typeof useDeleteApiAttendanceRuleMappingsId>[0]) {
  const afterChange = useAfterChange();
  return useDeleteApiAttendanceRuleMappingsId({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ id }) => {
        const result = await deleteApiAttendanceRuleMappingsId(id);
        afterChange(result.items);
        return result;
      },
    },
  });
}

const ruleMappingService = createCrudService({
  useList: useRuleMappingList,
  useCreate: useCreateRuleMapping,
  useUpdate: useUpdateRuleMapping,
  useDelete: useDeleteRuleMapping,
  listKey: getGetApiAttendanceRuleMappingsQueryKey,
  policy: AttendancePermissions.RuleMappings.Default,
  supportsFilter: true,
});

function NameCell(props: { row: RuleMappingDto }) {
  const L = useLocalization();
  const fullNameOnly = props.row.isExact ?? matchesFullNameOnly(props.row.name);
  return (
    <div>
      <div>{props.row.name}</div>
      <div className="text-muted-foreground text-xs">
        {L(fullNameOnly ? "App::RuleMappingMatchFullName" : "App::RuleMappingMatchWithoutParentheses")}
      </div>
    </div>
  );
}

function TargetCell(props: { row: RuleMappingDto }) {
  const L = useLocalization();
  if (!props.row.attendanceGroupId) {
    return <StatusBadge status="neutral">{L("App::RuleMappingIgnored")}</StatusBadge>;
  }
  return props.row.attendanceGroupName ?? "";
}

function EffectiveToCell(props: { row: RuleMappingDto }) {
  const L = useLocalization();
  return props.row.effectiveTo ? (
    <span className="tabular-nums">{dateOnly(props.row.effectiveTo)}</span>
  ) : (
    <span className="text-muted-foreground">{L("App::RuleMappingOpenEnded")}</span>
  );
}

const col = createAbpColumns<RuleMappingDto>();
// 列 id 与 pageMappings 认得的排序字段一一对应；加列时两边一起改，否则排序箭头点了没反应
const columns = [
  col.text("name", "App::RuleMappingName", { cell: ({ row }) => <NameCell row={row.original} /> }),
  col.text("attendanceGroupName", "App::RuleMappingTarget", {
    cell: ({ row }) => <TargetCell row={row.original} />,
  }),
  col.date("effectiveFrom", "App::RuleMappingEffectiveFrom", { meta: { className: "tabular-nums" } }),
  col.text("effectiveTo", "App::RuleMappingEffectiveTo", {
    cell: ({ row }) => <EffectiveToCell row={row.original} />,
  }),
];

function RuleMappingsPage() {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showBackendError = useBackendErrorToast();
  const afterChange = useAfterChange();
  const { today } = Route.useLoaderData();
  const [regenerateOpen, setRegenerateOpen] = useState(false);

  const range = useMemo(() => unregisteredRange(today), [today]);
  const unregistered = useGetApiAttendanceRuleMappingsUnregistered(range);

  const sheet = useAbpSheet(ruleMappingService, {
    emptyValues: EMPTY_VALUES,
    toValues,
    toCreate: toCreateInput,
    toUpdate: toUpdateInput,
    schema: () => createRuleMappingSchema(L),
    title: (mode, record) =>
      mode === "create" ? L("App::RuleMappingCreateTitle") : (record?.name ?? ""),
  });

  const t = useAbpTable(ruleMappingService, { columns, onOpen: sheet.open });

  const invalidateList = () =>
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceRuleMappingsQueryKey() });

  const ignore = usePostApiAttendanceRuleMappings({
    mutation: {
      onSuccess: (saved) => {
        toast.success(L("App::RuleMappingIgnoredSaved", saved.name ?? ""));
        void invalidateList();
        afterChange(saved.recalculationSkipped);
      },
      onError: showBackendError,
    },
  });

  const regenerate = usePostApiAttendanceRuleMappingsRegenerateAll({
    mutation: {
      onSuccess: (result) => {
        toast.success(L("App::RuleMappingRegenerateStarted"));
        void invalidateList();
        afterChange(result.items);
      },
      onError: showBackendError,
    },
  });

  const registerToGroup = (item: UnregisteredRuleDto) =>
    // 没有 id 的半成品记录：抽屉按新建提交，只是名称与起始日已经填好
    void sheet.open("create", { name: item.ruleName, effectiveFrom: item.firstDate });

  const registerAsIgnored = (item: UnregisteredRuleDto) => {
    if (!item.ruleName || !item.firstDate) return;
    ignore.mutate({
      data: { name: item.ruleName, attendanceGroupId: null, effectiveFrom: item.firstDate },
    });
  };

  const groupOptions = useAttendanceGroupOptions(sheet.record?.attendanceGroupId);
  const targetOptions = useMemo(
    () => [...groupOptions, { value: IGNORE_TARGET, label: L("App::RuleMappingIgnoreOption") }],
    [groupOptions, L],
  );
  const nameValue = useStore(sheet.form.store, (state) => state.values.name);
  const isCreate = sheet.mode === "create";

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::RuleMappings")}</h1>
      <p className="text-muted-foreground text-sm">{L("App::RuleMappingsDesc")}</p>

      <StartDateSection
        onSaved={(skipped) => {
          void invalidateList();
          afterChange(skipped);
        }}
      />

      <UnregisteredSection
        items={unregistered.data?.items ?? []}
        pending={ignore.isPending}
        onRegister={registerToGroup}
        onIgnore={registerAsIgnored}
      />

      <t.Table searchPlaceholder={L("App::RuleMappingSearchPlaceholder")}>
        {/* 「新增」是内建的 primary 按钮，一个视图至多一个 primary，重建降为 outline */}
        <t.Toolbar>
          <PermissionGuard policy={AttendancePermissions.RuleMappings.Update}>
            <Button type="button" variant="outline" size="sm" onClick={() => setRegenerateOpen(true)}>
              <RefreshCw className="size-3.5" />
              {L("App::RuleMappingRegenerateAll")}
            </Button>
          </PermissionGuard>
        </t.Toolbar>
      </t.Table>

      <sheet.Sheet>
        <sheet.form.AppForm>
          <sheet.form.FormErrors />
        </sheet.form.AppForm>

        <sheet.form.AppField name="name">
          {(field) => (
            <field.TextField
              label={L("App::RuleMappingName")}
              required
              // 名称是这条登记的身份，后端的修改接口不收它；要改名只能删了重建
              disabled={!isCreate}
              description={
                isCreate
                  ? L(
                      matchesFullNameOnly(nameValue)
                        ? "App::RuleMappingNameHintFullName"
                        : "App::RuleMappingNameHint",
                    )
                  : L("App::RuleMappingNameReadOnly")
              }
            />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="target">
          {(field) => (
            <field.SelectField
              label={L("App::RuleMappingTarget")}
              options={targetOptions}
              required
              disabled={sheet.readOnly}
            />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="effectiveFrom">
          {(field) => (
            <field.DateField
              label={L("App::RuleMappingEffectiveFrom")}
              required
              disabled={sheet.readOnly}
            />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="effectiveTo">
          {(field) => (
            <field.DateField
              label={L("App::RuleMappingEffectiveTo")}
              description={L("App::RuleMappingEffectiveToHint")}
              disabled={sheet.readOnly}
            />
          )}
        </sheet.form.AppField>
      </sheet.Sheet>

      <AlertDialog open={regenerateOpen} onOpenChange={setRegenerateOpen}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::RuleMappingRegenerateAll")}</AlertDialogTitle>
            <AlertDialogDescription>{L("App::RuleMappingRegenerateConfirm")}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction onClick={() => regenerate.mutate()}>
              {L("App::RuleMappingRegenerateSubmit")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
