import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useMutation, useQueries, useQueryClient } from "@tanstack/react-query";
import { createFileRoute, useNavigate } from "@tanstack/react-router";
import { RefreshCw, Tag, Trash2 } from "lucide-react";
import { createContext, useCallback, useContext, useEffect, useMemo } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  deleteApiAttendanceAssignmentRulesId,
  getApiAttendanceAssignmentRulesId,
  getGetApiAttendanceAssignmentRulesQueryKey,
  postApiAttendanceAssignmentRules,
  postApiAttendanceAssignmentRulesExpand,
  postApiAttendanceAssignmentRulesExpandPreview,
  postApiAttendanceAssignmentRulesIdDeletePreview,
  postApiAttendanceAssignmentRulesIdExpand,
  postApiAttendanceAssignmentRulesIdExpandPreview,
  postApiAttendanceAssignmentRulesPreview,
  putApiAttendanceAssignmentRulesId,
  useDeleteApiAttendanceAssignmentRulesId,
  useGetApiAttendanceAssignmentRules,
  usePostApiAttendanceAssignmentRules,
  usePutApiAttendanceAssignmentRulesId,
} from "@/api/endpoints/assignment-rule/assignment-rule";
import { useGetApiAttendanceDepartments } from "@/api/endpoints/department/department";
import { getGetApiAttendanceAssignmentsQueryKey } from "@/api/endpoints/employee-assignment/employee-assignment";
import { getGetApiAttendanceEmployeesIdQueryOptions } from "@/api/endpoints/employee/employee";
import type {
  JcStackAttendanceScheduleAssignmentRuleDto,
  JcStackAttendanceScheduleCreateUpdateAssignmentRuleDto,
  JcStackAttendanceScheduleExpansionOutcomeDto,
  ListResultDtoOfDepartmentDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { SubmitCancelledError } from "@/components/abp/crud/abp-form-errors";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { type DepartmentNodeData, flattenWithDepth } from "@/components/attendance/department-tree";
import { DepartmentCell, GroupCell, shortId } from "@/components/attendance/entity-cells";
import type { ConflictActions } from "@/components/attendance/expansion-plan-dialog";
import { type ConfirmPlan, useConfirmPlan } from "@/components/attendance/expansion-plan-dialog";
import {
  loadEmployeeOptions,
  useAttendanceGroupLabels,
  useAttendanceGroupOptions,
  useEmployeeTagOptions,
} from "@/components/attendance/lookups";
import { Field, FieldLabel } from "@/components/ui/field";
import { Skeleton } from "@/components/ui/skeleton";
import { Button } from "@/components/ui/button";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import {
  createRuleSchema,
  EMPTY_VALUES,
  nextPriorityAgainst,
  toInput,
  toValues,
} from "@/routes/_layout/_authed/assignment-rules/-rule-form";
import { RuleMembersTab } from "@/routes/_layout/_authed/assignment-rules/-rule-members";

/** 分配页的「查看规则」深链到这里：`?open=<ruleId>` 直接打开该规则的查看态抽屉。 */
const ruleSearchSchema = z.object({ open: z.string().optional().catch(undefined) });

export const Route = createFileRoute("/_layout/_authed/assignment-rules/")({
  beforeLoad: requirePermission(AttendancePermissions.Assignments.Default),
  validateSearch: ruleSearchSchema,
  component: AssignmentRulesRoute,
});

/**
 * 保存前的影响确认。`useCreateAssignmentRule` 这类 hook 由 `useAbpSheet` 在页面组件内部调用，
 * 取不到页面自己的局部变量，确认框因此经 context 下发（provider 在页面的外层组件）。
 */
const ConfirmPlanContext = createContext<ConfirmPlan["confirm"]>(() => {
  throw new Error("ConfirmPlanContext provider missing");
});

/** 端点不分页，只认关键字：丢掉分页参数并合成 totalCount，与 departments 同一处方。 */
function useAssignmentRuleList(params: ListParams) {
  const query = useGetApiAttendanceAssignmentRules({
    Filter: params.Filter,
    Sorting: params.Sorting,
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  });
  return {
    ...query,
    data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
  };
}

/** 刷新即对账：后端会按规则新增、调整、关闭分配，三数全零说明分配已经和规则一致。 */
function useExpansionReporter() {
  const L = useLocalization();
  return useCallback(
    (outcome: JcStackAttendanceScheduleExpansionOutcomeDto | undefined) => {
      const created = outcome?.created ?? 0;
      const updated = outcome?.updated ?? 0;
      const closed = outcome?.closed ?? 0;
      toast.success(
        created + updated + closed === 0
          ? L("App::RuleExpandedNone")
          : L("App::RuleExpandedSummary", created, updated, closed),
      );
    },
    [L],
  );
}

/**
 * 保存预览里冲突的就地处置。
 *
 * 两个动作都只改草稿、随即重算预览，不先落库：使用者还没点确认，这时候写进数据库，等于
 * 「看一眼预览」就改了配置。取消时草稿连同调整一起丢掉，正是该有的结果。
 *
 * 优先级也只动草稿自己这一侧——新建的规则还没有实体可供服务端排序，把「让对方优先」实现成
 * 「本规则降到对方之下」，创建与编辑就走同一条路。
 */
function useDraftConflictActions() {
  return useCallback(
    (draft: JcStackAttendanceScheduleCreateUpdateAssignmentRuleDto, id: string | undefined) => {
      const preview = () => postApiAttendanceAssignmentRulesPreview({ ...draft, id });
      const actions: ConflictActions = {
        prioritise: async (winner, all) => {
          // 能动的只有草稿这一侧：本规则赢就升到其余规则之上，别人赢就把本规则降到它们之下
          const others = all.filter((rule) => rule.isTarget !== true).map((rule) => rule.priority ?? 0);
          draft.priority = nextPriorityAgainst(others, winner.isTarget === true ? "above" : "below");
          return preview();
        },
        exclude: async (employeeId) => {
          draft.excludedEmployeeIds = [...(draft.excludedEmployeeIds ?? []), employeeId];
          return preview();
        },
      };
      return actions;
    },
    [],
  );
}

/** useAbpSheet 转发给 service 的 onSuccess 不带响应体（见 crud-service 的 MutationCbs），
 *  保存时后端随响应带回的 lastExpansion 只能在 hook 这一层接住；先调原回调，
 *  抽屉的「已保存」才会排在对账结果之前。
 *
 *  保存会立刻按规则对账分配，所以 mutationFn 先调预览把影响摆出来；用户放弃时抛
 *  `SubmitCancelledError`，抽屉停在原地、已填的值不丢，也不报错。 */
function useCreateAssignmentRule(
  options?: Parameters<typeof usePostApiAttendanceAssignmentRules>[0],
) {
  const L = useLocalization();
  const report = useExpansionReporter();
  const confirm = useContext(ConfirmPlanContext);
  const buildActions = useDraftConflictActions();
  return usePostApiAttendanceAssignmentRules({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ data }) => {
        // 草稿可能在预览里被就地改过（排除某人、调优先级），提交的必须是改过的那一份
        const draft = { ...data };
        const plan = await postApiAttendanceAssignmentRulesPreview(draft);
        const actions = buildActions(draft, undefined);
        if (!(await confirm(plan, L("App::RuleSavePreviewTitle"), undefined, actions)))
          throw new SubmitCancelledError();
        return postApiAttendanceAssignmentRules(draft);
      },
      onSuccess: (...args) => {
        options?.mutation?.onSuccess?.(...args);
        if (args[0]?.lastExpansion) report(args[0].lastExpansion);
      },
    },
  });
}

function useUpdateAssignmentRule(
  options?: Parameters<typeof usePutApiAttendanceAssignmentRulesId>[0],
) {
  const L = useLocalization();
  const report = useExpansionReporter();
  const confirm = useContext(ConfirmPlanContext);
  const buildActions = useDraftConflictActions();
  return usePutApiAttendanceAssignmentRulesId({
    ...options,
    mutation: {
      ...options?.mutation,
      mutationFn: async ({ id, data }) => {
        const draft = { ...data };
        const plan = await postApiAttendanceAssignmentRulesPreview({ ...draft, id });
        const actions = buildActions(draft, id);
        if (!(await confirm(plan, L("App::RuleSavePreviewTitle"), undefined, actions)))
          throw new SubmitCancelledError();
        return putApiAttendanceAssignmentRulesId(id, draft);
      },
      onSuccess: (...args) => {
        options?.mutation?.onSuccess?.(...args);
        if (args[0]?.lastExpansion) report(args[0].lastExpansion);
      },
    },
  });
}

const assignmentRuleService = createCrudService({
  useList: useAssignmentRuleList,
  useCreate: useCreateAssignmentRule,
  useUpdate: useUpdateAssignmentRule,
  useDelete: useDeleteApiAttendanceAssignmentRulesId,
  listKey: getGetApiAttendanceAssignmentRulesQueryKey,
  policy: AttendancePermissions.Assignments.Default,
  supportsFilter: true,
});

const EMPTY_EXCLUDED_IDS: string[] = [];

/**
 * `AssignmentRuleDto.excludedEmployeeIds` 只有 id、没有姓名（不像 `EmployeeAssignmentDto`
 * 带 `employeeName`），逐个查详情把它们换成姓名。排除名单在实践中是个位数，不值得为此
 * 加一个批量按 id 查询的后端接口；react-query 按 queryKey 缓存，同一 id 不重复请求。
 * 查不到的 id（已删除的员工）回落到 id 前缀，而不是显示完整 GUID。
 */
function useExcludedEmployeeOptions(ids: string[]) {
  const queries = useMemo(
    () => ids.map((id) => ({ ...getGetApiAttendanceEmployeesIdQueryOptions(id), staleTime: 5 * 60 * 1000 })),
    [ids],
  );
  const results = useQueries({ queries });
  const options = ids.map((id, index) => ({
    value: id,
    label: results[index]?.data?.name || shortId(id),
  }));
  const loading = results.some((result) => result.isLoading);
  return { options, loading };
}

const col = createAbpColumns<JcStackAttendanceScheduleAssignmentRuleDto>();
const columns = [
  col.display({
    id: "attendanceGroupId",
    header: columnHeader("App::RuleGroup"),
    cell: ({ row }) => <GroupCell id={row.original.attendanceGroupId} />,
    enableSorting: false,
  }),
  col.display({
    id: "scope",
    header: columnHeader("App::RuleScope"),
    cell: ({ row }) =>
      row.original.tagId ? (
        <span className="inline-flex items-center gap-1">
          <Tag aria-hidden width={14} height={14} className="text-muted-foreground" />
          {row.original.tagName || shortId(row.original.tagId)}
        </span>
      ) : (
        <DepartmentCell id={row.original.departmentId ?? undefined} />
      ),
    enableSorting: false,
  }),
  col.bool("includeSubDepartments", "App::RuleIncludeSub"),
  col.date("effectiveDate", "App::AssignmentEffectiveDate"),
  col.date("expiryDate", "App::AssignmentExpiryDate", {
    cell: ({ row }) => row.original.expiryDate?.slice(0, 10) || "—",
  }),
  col.display({
    id: "excludedEmployeeIds",
    header: columnHeader("App::RuleExcludedCount"),
    cell: ({ row }) => row.original.excludedEmployeeIds?.length ?? 0,
    meta: { align: "right", className: "tabular-nums" },
  }),
];

function AssignmentRulesRoute() {
  const plan = useConfirmPlan();
  return (
    <ConfirmPlanContext.Provider value={plan.confirm}>
      <AssignmentRulesPage confirm={plan.confirm} />
      {plan.dialog}
    </ConfirmPlanContext.Provider>
  );
}

function AssignmentRulesPage(props: { confirm: ConfirmPlan["confirm"] }) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const canUpdate = can(AttendancePermissions.Assignments.Update);
  const canDelete = can(AttendancePermissions.Assignments.Delete);
  const queryClient = useQueryClient();
  const groupLabels = useAttendanceGroupLabels();
  const tagOptions = useEmployeeTagOptions();
  const targetKindOptions = useMemo(
    () => [
      { value: "department", label: L("App::RuleTargetDepartment") },
      { value: "tag", label: L("App::RuleTargetTag") },
    ],
    [L],
  );
  const { confirm } = props;
  const navigate = useNavigate();
  const openRuleId = Route.useSearch().open;

  const departmentsQuery = useGetApiAttendanceDepartments<ListResultDtoOfDepartmentDto>();
  const departmentNodes = useMemo<DepartmentNodeData[]>(
    () =>
      (departmentsQuery.data?.items ?? []).flatMap((item) =>
        item.id === undefined
          ? []
          : [
              {
                id: item.id,
                code: item.code ?? undefined,
                name: item.name ?? "",
                parentId: item.parentId ?? undefined,
              },
            ],
      ),
    [departmentsQuery.data],
  );
  const departmentOptions = useMemo(
    () =>
      flattenWithDepth(departmentNodes).map(({ item, depth }) => ({
        value: item.id,
        label: "　".repeat(depth) + item.name,
      })),
    [departmentNodes],
  );

  const sheet = useAbpSheet(assignmentRuleService, {
    emptyValues: EMPTY_VALUES,
    toValues,
    toCreate: toInput,
    toUpdate: toInput,
    schema: () => createRuleSchema(L),
    // 新建态给宾语；一条规则讲的是「哪个部门进哪个组」，编辑/查看态以部门领衔，考勤组放副标题。
    title: (mode, record) =>
      mode === "create"
        ? L("App::AssignmentRuleCreateTitle")
        : (record?.tagName ??
          departmentNodes.find((node) => node.id === record?.departmentId)?.name ??
          shortId(record?.tagId ?? record?.departmentId ?? undefined)),
    subtitle: (mode, record) =>
      mode === "create"
        ? undefined
        : groupLabels.get(record?.attendanceGroupId ?? ""),
  });

  // 深链进来时先取规则本身再开抽屉：列表是分页的，要打开的那条不一定在当前页。
  // 参数消费后立刻抹掉，否则刷新会再弹一次。
  const sheetOpen = sheet.open;
  useEffect(() => {
    if (openRuleId === undefined) return;
    void navigate({ to: "/assignment-rules", search: {}, replace: true });
    void (async () => {
      // 规则可能已被删除（分配行上的 ruleId 会留在那里）。这不是错误，是解释：说清那条分配的来历。
      const rule = await getApiAttendanceAssignmentRulesId(openRuleId).catch(() => undefined);
      if (rule === undefined) {
        toast.info(L("App::AssignmentRuleDeleted"));
        return;
      }
      void sheetOpen("view", rule);
    })();
  }, [openRuleId, navigate, sheetOpen, L]);

  // 只按抽屉打开时的记录解析一次，不随用户在多选框里增删候选人而重新请求；
  // 新增的候选人已经从 loadEmployeeOptions 的搜索结果里带着名字了。
  const excludedIds = sheet.record?.excludedEmployeeIds ?? EMPTY_EXCLUDED_IDS;
  const excludedEmployeeNames = useExcludedEmployeeOptions(excludedIds);
  const sheetGroupOptions = useAttendanceGroupOptions(sheet.record?.attendanceGroupId);

  // 下拉只列在用标签，新建或改指停用标签后端会拒绝；但停用前留下的规则仍指着它，
  // 不把它补进选项，查看态只剩一串 id，编辑态也认不出原值
  const ruleTagOptions = useMemo(() => {
    const current = sheet.record;
    if (!current?.tagId || tagOptions.some((option) => option.value === current.tagId)) return tagOptions;
    return [
      ...tagOptions,
      { value: current.tagId, label: L("App::RuleTagInactive", current.tagName ?? shortId(current.tagId)) },
    ];
  }, [tagOptions, sheet.record, L]);

  const reportError = useBackendErrorToast();

  const reportExpanded = useExpansionReporter();

  // 刷新只维护分配，规则本身不变，因此只失效分配列表的查询键，不失效规则列表。
  const afterExpanded = useCallback(
    (outcome: JcStackAttendanceScheduleExpansionOutcomeDto | undefined) => {
      if (outcome === undefined) return;
      void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentsQueryKey() });
      reportExpanded(outcome);
    },
    [queryClient, reportExpanded],
  );

  const refreshRule = useMutation({
    mutationFn: async (id: string) => {
      const plan = await postApiAttendanceAssignmentRulesIdExpandPreview(id);
      if (!(await confirm(plan, L("App::RuleRefreshPreviewTitle")))) return undefined;
      return postApiAttendanceAssignmentRulesIdExpand(id);
    },
    onSuccess: afterExpanded,
    onError: reportError,
  });

  const refreshAll = useMutation({
    mutationFn: async () => {
      const plan = await postApiAttendanceAssignmentRulesExpandPreview();
      if (!(await confirm(plan, L("App::RuleRefreshPreviewTitle")))) return undefined;
      return postApiAttendanceAssignmentRulesExpand();
    },
    onSuccess: afterExpanded,
    onError: reportError,
  });

  const deleteRule = useMutation({
    mutationFn: async (id: string) => {
      const plan = await postApiAttendanceAssignmentRulesIdDeletePreview(id);
      const title = L("App::RuleDeletePreviewTitle");
      if (!(await confirm(plan, title, L("App::RuleDeleteConfirm")))) return false;
      await deleteApiAttendanceAssignmentRulesId(id);
      return true;
    },
    onSuccess: (deleted) => {
      if (!deleted) return;
      void queryClient.invalidateQueries({ queryKey: assignmentRuleService.listKey() });
      // 删除会撤销/截止后端的分配，员工分配页的列表必须跟着失效。
      void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentsQueryKey() });
      toast.success(L("Crud:Deleted"));
    },
    onError: reportError,
  });

  // 「刷新此规则的分配」与「删除」都先预览再确认，走不了内置的通用确认项，因此关掉内置删除项、
  // 经 row.menu 自己接两项。依赖数组里只放 mutate（跨渲染稳定），不放 mutation 对象本身。
  const refreshRuleMutate = refreshRule.mutate;
  const deleteRuleMutate = deleteRule.mutate;
  const rowMenu = useCallback(
    (record: JcStackAttendanceScheduleAssignmentRuleDto) => {
      // 无权限时必须整体返回 null，不能返回一个子项全假的 Fragment：RowActionsMenu 只按
      // "extraItems 是否非空" 判断要不要渲染「···」按钮，空 Fragment 仍是真值，会开出一个空菜单。
      if (!canUpdate && !canDelete) return null;
      return (
        <>
          {canUpdate && (
            <DropdownMenuItem
              onSelect={(event) => {
                event.preventDefault();
                if (record.id) refreshRuleMutate(record.id);
              }}
            >
              <RefreshCw width={14} height={14} />
              {L("App::RuleRefresh")}
            </DropdownMenuItem>
          )}
          {canDelete && (
            <DropdownMenuItem
              variant="destructive"
              onSelect={(event) => {
                event.preventDefault();
                if (record.id) deleteRuleMutate(record.id);
              }}
            >
              <Trash2 width={14} height={14} />
              {L("Crud:Delete")}
            </DropdownMenuItem>
          )}
        </>
      );
    },
    [canUpdate, canDelete, L, refreshRuleMutate, deleteRuleMutate],
  );

  const t = useAbpTable(assignmentRuleService, {
    columns,
    onOpen: sheet.open,
    row: { delete: false, menu: rowMenu },
  });

  const ruleFields = (
    <>
      <sheet.form.AppForm>
        <sheet.form.FormErrors />
      </sheet.form.AppForm>

      <sheet.form.AppField name="attendanceGroupId">
        {(field) => (
          <field.SelectField
            label={L("App::RuleGroup")}
            required
            options={sheetGroupOptions}
            disabled={sheet.readOnly}
          />
        )}
      </sheet.form.AppField>

      <sheet.form.AppField name="targetKind">
        {(field) => (
          <field.SelectField
            label={L("App::RuleTargetKind")}
            required
            options={targetKindOptions}
            disabled={sheet.readOnly}
          />
        )}
      </sheet.form.AppField>

      <sheet.form.AppField name="priority">
        {(field) => (
          <field.NumberField
            label={L("App::RulePriority")}
            description={L("App::RulePriorityHint")}
            required
            disabled={sheet.readOnly}
          />
        )}
      </sheet.form.AppField>

      <sheet.form.Subscribe selector={(state) => state.values.targetKind}>
        {(targetKind) =>
          targetKind === "tag" ? (
            <sheet.form.AppField name="tagId">
              {(field) => (
                <field.ComboboxField
                  label={L("App::RuleTag")}
                  required
                  options={ruleTagOptions}
                  disabled={sheet.readOnly}
                />
              )}
            </sheet.form.AppField>
          ) : (
            <>
              <sheet.form.AppField name="departmentId">
                {(field) => (
                  <field.ComboboxField
                    label={L("App::RuleDepartment")}
                    required
                    options={departmentOptions}
                    disabled={sheet.readOnly}
                  />
                )}
              </sheet.form.AppField>

              <sheet.form.AppField name="includeSubDepartments">
                {(field) => (
                  <field.SwitchField label={L("App::RuleIncludeSub")} disabled={sheet.readOnly} />
                )}
              </sheet.form.AppField>
            </>
          )
        }
      </sheet.form.Subscribe>

      <sheet.form.AppField name="effectiveDate">
        {(field) => (
          <field.DateField label={L("App::AssignmentEffectiveDate")} required disabled={sheet.readOnly} />
        )}
      </sheet.form.AppField>

      <sheet.form.AppField name="expiryDate">
        {(field) => <field.DateField label={L("App::AssignmentExpiryDate")} disabled={sheet.readOnly} />}
      </sheet.form.AppField>

      {excludedEmployeeNames.loading ? (
        <Field>
          <FieldLabel>{L("App::RuleExcluded")}</FieldLabel>
          <Skeleton className="h-9 w-full" />
        </Field>
      ) : (
        <sheet.form.AppField name="excludedEmployeeIds">
          {(field) => (
            <field.MultiComboboxField
              label={L("App::RuleExcluded")}
              description={L("App::RuleExcludedHint")}
              options={excludedEmployeeNames.options}
              loadOptions={loadEmployeeOptions}
              editable={!sheet.readOnly}
            />
          )}
        </sheet.form.AppField>
      )}
    </>
  );

  const record = sheet.record;
  const showMembers = sheet.mode === "view" && record?.id !== undefined;

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::AssignmentRules")}</h1>
      <p className="text-muted-foreground text-sm">{L("App::AssignmentRulesDesc")}</p>

      <t.Table>
        <t.Toolbar>
          <PermissionGuard policy={AttendancePermissions.Assignments.Update}>
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={refreshAll.isPending}
              onClick={() => refreshAll.mutate()}
            >
              {L("App::RuleRefreshAll")}
            </Button>
          </PermissionGuard>
        </t.Toolbar>
      </t.Table>

      <sheet.Sheet size={showMembers ? "xl" : undefined}>
        {showMembers && record ? (
          <Tabs defaultValue="rule">
            <TabsList>
              <TabsTrigger value="rule">{L("App::RuleDetail")}</TabsTrigger>
              <TabsTrigger value="members">{L("App::RuleMembers")}</TabsTrigger>
            </TabsList>
            <TabsContent value="rule" className="space-y-4">
              {ruleFields}
            </TabsContent>
            <TabsContent value="members">
              <RuleMembersTab rule={record} confirm={confirm} />
            </TabsContent>
          </Tabs>
        ) : (
          ruleFields
        )}
      </sheet.Sheet>
    </section>
  );
}
