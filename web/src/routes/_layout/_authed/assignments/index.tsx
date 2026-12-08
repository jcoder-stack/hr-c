import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useStore } from "@tanstack/react-form";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, useNavigate } from "@tanstack/react-router";
import { ListTree, Lock, Pencil, ScrollText, Trash2, TriangleAlert } from "lucide-react";
import { useCallback, useEffect, useMemo, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getGetApiAttendanceAssignmentsQueryKey,
  useDeleteApiAttendanceAssignmentsId,
  useGetApiAttendanceAssignments,
  usePostApiAttendanceAssignments,
  usePostApiAttendanceAssignmentsBatch,
  usePutApiAttendanceAssignmentsId,
} from "@/api/endpoints/employee-assignment/employee-assignment";
import { getApiAttendanceEmployeesId } from "@/api/endpoints/employee/employee";
import type { JcStackAttendanceScheduleEmployeeAssignmentDto } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { EmployeeAssignmentsSheet } from "@/components/attendance/employee-assignments-sheet";
import {
  AssignmentSourceBadge,
  EmployeeCell,
  GroupCell,
  shortId,
} from "@/components/attendance/entity-cells";
import {
  loadEmployeeOptions,
  useAttendanceGroupLabels,
  useAttendanceGroupOptions,
  useAttendanceGroupWorkPatternTypes,
  useDepartmentTreeOptions,
} from "@/components/attendance/lookups";
import { formatPeriod } from "@/components/attendance/time";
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
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import {
  ASSIGNMENT_SOURCE_KEYS,
  assignmentAnchorVisibility,
  type BatchFormValues,
  createAssignmentSchema,
  EMPTY_VALUES,
  findOverriddenRuleAssignments,
  isRuleGenerated,
  isSystemManaged,
  managedHintKey,
  resolveUpdateAnchorVisible,
  toBatchInput,
  toCreateInput,
  toUpdateInput,
  toValues,
} from "@/routes/_layout/_authed/assignments/-assignment-form";
import { BatchDialog } from "@/routes/_layout/_authed/assignments/-batch-dialog";
import { PendingTab } from "@/routes/_layout/_authed/assignments/-pending-tab";

/** 规则成员页签与「待处理」的「建手工分配」都深链到这里；`create` 只认真值，链接里写成
 *  数字 1 或字符串 "1" 都行，写错不该把整个路由打挂，所以不校验取值只做归一。 */
const assignmentSearchSchema = z.object({
  // 归一成 `true | undefined` 而不是布尔：消费后用 `search: {}` 清参数时，
  // 一个恒定义的 false 会被序列化成 `?create=false` 留在地址栏里。
  create: z
    .unknown()
    .optional()
    .transform((value) => (value === true || value === 1 || value === "1" ? true : undefined)),
  employeeId: z.string().optional().catch(undefined),
});

export const Route = createFileRoute("/_layout/_authed/assignments/")({
  beforeLoad: requirePermission(AttendancePermissions.Assignments.Default),
  validateSearch: assignmentSearchSchema,
  component: AssignmentsPage,
});

const assignmentService = createCrudService({
  useList: useGetApiAttendanceAssignments,
  useCreate: usePostApiAttendanceAssignments,
  useUpdate: usePutApiAttendanceAssignmentsId,
  useDelete: useDeleteApiAttendanceAssignmentsId,
  listKey: getGetApiAttendanceAssignmentsQueryKey,
  policy: AttendancePermissions.Assignments.Default,
  supportsFilter: true,
});

const col = createAbpColumns<JcStackAttendanceScheduleEmployeeAssignmentDto>();
const columns = [
  col.display({
    id: "employeeName",
    header: columnHeader("App::AssignmentEmployee"),
    cell: ({ row }) => <EmployeeCell name={row.original.employeeName} id={row.original.employeeId} />,
  }),
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  col.display({
    id: "attendanceGroupId",
    header: columnHeader("App::AssignmentGroup"),
    cell: ({ row }) => <GroupCell id={row.original.attendanceGroupId} />,
    enableSorting: false,
  }),
  col.date("effectiveDate", "App::AssignmentEffectiveDate"),
  col.date("expiryDate", "App::AssignmentExpiryDate", {
    cell: ({ row }) => row.original.expiryDate?.slice(0, 10) || "—",
  }),
  col.enum("source", "App::AssignmentSource", {
    map: ASSIGNMENT_SOURCE_KEYS,
    enableSorting: false,
    cell: ({ row }) => <AssignmentSourceBadge source={row.original.source} />,
  }),
];

function AssignmentsPage() {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  const can = usePermissionChecker();
  const canUpdate = can(AttendancePermissions.Assignments.Update);
  const canDelete = can(AttendancePermissions.Assignments.Delete);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const search = Route.useSearch();
  const groupOptions = useAttendanceGroupOptions();
  const groupLabels = useAttendanceGroupLabels();
  const groupWorkPatternTypes = useAttendanceGroupWorkPatternTypes();
  const departmentTreeOptions = useDepartmentTreeOptions();
  // 部门筛选与规则页同一形态：层级用全角空格缩进，label 仍是纯字符串好做关键字匹配。
  const departmentOptions = useMemo(
    () =>
      departmentTreeOptions.map((option) => ({
        value: option.value,
        label: "\u3000".repeat(option.depth) + option.label,
      })),
    [departmentTreeOptions],
  );

  const [batchOpen, setBatchOpen] = useState(false);
  const [inspectEmployeeId, setInspectEmployeeId] = useState<string | undefined>(undefined);
  const [deleteTarget, setDeleteTarget] = useState<JcStackAttendanceScheduleEmployeeAssignmentDto | null>(
    null,
  );

  const sheet = useAbpSheet(assignmentService, {
    emptyValues: EMPTY_VALUES,
    toValues,
    toCreate: (v) =>
      toCreateInput(v, assignmentAnchorVisibility(groupWorkPatternTypes.get(v.attendanceGroupId)).visible),
    toUpdate: (v) =>
      toUpdateInput(v, resolveUpdateAnchorVisible(groupWorkPatternTypes.get(v.attendanceGroupId))),
    // useAbpSheet 的 mode 还含 "view"；查看态不提交，此时的 schema 选哪个都不影响行为，编辑态复用即可。
    schema: (mode) =>
      createAssignmentSchema(L, mode === "create" ? "create" : "edit", (groupId) =>
        groupWorkPatternTypes.get(groupId),
      ),
    // 新建态给宾语；一条分配讲的是「谁进了哪个组」，编辑/查看态以员工领衔，考勤组放副标题。
    title: (mode, record) =>
      mode === "create"
        ? L("App::AssignmentCreateTitle")
        : record?.employeeName || shortId(record?.employeeId),
    subtitle: (mode, record) =>
      mode === "create"
        ? undefined
        : groupLabels.get(record?.attendanceGroupId ?? ""),
  });
  const sheetGroupOptions = useAttendanceGroupOptions(sheet.record?.attendanceGroupId);

  const deleteAssignment = useDeleteApiAttendanceAssignmentsId({
    mutation: {
      onSuccess: () => {
        void queryClient.invalidateQueries({ queryKey: assignmentService.listKey() });
        toast.success(L("Crud:Deleted"));
        setDeleteTarget(null);
      },
      onError: (error) => {
        showBackendError(error);
      },
    },
  });

  // 新建态预填：`useAbpSheet` 的 open 走 toValues，塞一个只带员工的伪记录即可，
  // 生效日期留空由 HR 自己定——预填一个「今天」等于替业务方做了决定。
  const sheetOpen = sheet.open;
  const openCreateFor = useCallback(
    (employeeId: string, employeeName?: string) => {
      void sheetOpen("create", {
        employeeId,
        employeeName,
      } as JcStackAttendanceScheduleEmployeeAssignmentDto);
    },
    [sheetOpen],
  );

  // 规则成员页签与「待处理」都用 `?create=1&employeeId=` 深链过来。消费后立刻把参数抹掉，
  // 否则刷新页面会再弹一次抽屉。姓名另取一次，不然选择器里回显的是一串 GUID。
  const createEmployeeId = search.create ? search.employeeId : undefined;
  useEffect(() => {
    if (createEmployeeId === undefined) return;
    void navigate({ to: "/assignments", search: {}, replace: true });
    void (async () => {
      const employee = await getApiAttendanceEmployeesId(createEmployeeId).catch(() => undefined);
      openCreateFor(createEmployeeId, employee?.name ?? undefined);
    })();
  }, [createEmployeeId, navigate, openCreateFor]);

  const viewRule = useCallback(
    (ruleId: string) => {
      void navigate({ to: "/assignment-rules", search: { open: ruleId } });
    },
    [navigate],
  );

  const batchAssign = usePostApiAttendanceAssignmentsBatch();
  const batchAssignMutateAsync = batchAssign.mutateAsync;
  const submitBatch = useCallback(
    async (value: BatchFormValues) => {
      const result = await batchAssignMutateAsync({
        data: toBatchInput(
          value,
          assignmentAnchorVisibility(groupWorkPatternTypes.get(value.attendanceGroupId)).visible,
        ),
      });
      setBatchOpen(false);
      void queryClient.invalidateQueries({ queryKey: assignmentService.listKey() });
      toast.success(L.plural("App::AssignmentBatchDone", result.items?.length ?? 0));
    },
    [batchAssignMutateAsync, queryClient, groupWorkPatternTypes, L],
  );

  // 规则展开出的行手工改了也会在下次展开时被重新覆盖，行菜单里不给编辑/删除入口，
  // 用行尾的锁形图标 + title 说明原因。row.edit/row.delete 因此整表关闭，编辑改由这里手动接 sheet.open。
  // 「查看分配与规则」对所有行开放（路由已要求 Assignments.Default），菜单因此恒非空。
  const rowMenu = useCallback(
    (record: JcStackAttendanceScheduleEmployeeAssignmentDto) => {
      const editable = !isSystemManaged(record.source);
      return (
        <>
          <DropdownMenuItem onSelect={() => setInspectEmployeeId(record.employeeId)}>
            <ListTree width={14} height={14} />
            {L("App::EmployeeAssignmentsView")}
          </DropdownMenuItem>
          {editable && canUpdate && (
            <DropdownMenuItem onSelect={() => sheet.open("edit", record)}>
              <Pencil width={14} height={14} />
              {L("Form:Edit")}
            </DropdownMenuItem>
          )}
          {editable && canDelete && (
            <DropdownMenuItem variant="destructive" onSelect={() => setDeleteTarget(record)}>
              <Trash2 width={14} height={14} />
              {L("Crud:Delete")}
            </DropdownMenuItem>
          )}
          {isRuleGenerated(record.source) && record.ruleId && (
            <DropdownMenuItem onSelect={() => viewRule(record.ruleId as string)}>
              <ScrollText width={14} height={14} />
              {L("App::AssignmentViewRule")}
            </DropdownMenuItem>
          )}
        </>
      );
    },
    [canUpdate, canDelete, L, sheet.open, viewRule],
  );

  const rowActions = useCallback(
    (record: JcStackAttendanceScheduleEmployeeAssignmentDto) => {
      const hint = managedHintKey(record.source);
      return hint ? (
        <span title={L(hint)}>
          <Lock width={16} height={16} className="text-muted-foreground" />
        </span>
      ) : null;
    },
    [L],
  );

  // 默认行点击会经 onOpen 打开查看态，而 SheetForm 的编辑铅笔只按 canEdit（权限）出现，
  // 不认来源——系统维护的行不拦这里的话，查看态照样能一路点进编辑。留空 click 而不是 row.click:
  // false，后者会让 showView 变真、给这些行也长出一个「···」查看菜单项，比现状更糟。
  const rowClick = useCallback(
    (record: JcStackAttendanceScheduleEmployeeAssignmentDto) => {
      if (!isSystemManaged(record.source)) sheet.open("view", record);
    },
    [sheet.open],
  );

  const t = useAbpTable(assignmentService, {
    columns,
    query: {
      defaults: { EmployeeId: "", AttendanceGroupId: "", DepartmentId: "", Source: "", ActiveOn: "" },
    },
    onOpen: sheet.open,
    row: { edit: false, delete: false, click: rowClick, menu: rowMenu, actions: rowActions },
  });

  // 手工分配会静默盖掉同期的部门规则分配（优先级 手工 > 部门规则 > 默认组），
  // 表单里按当前填写的员工与区间提示一次；只提示不拦截，提交照常。
  const formValues = useStore(sheet.form.store, (state) => state.values);
  const overlapQuery = useGetApiAttendanceAssignments(
    { EmployeeId: formValues.employeeId, MaxResultCount: 200 },
    { query: { enabled: sheet.mode !== undefined && !sheet.readOnly && formValues.employeeId !== "" } },
  );
  const overriddenRules = useMemo(
    () => findOverriddenRuleAssignments(overlapQuery.data?.items ?? [], formValues, sheet.record?.id),
    [overlapQuery.data, formValues, sheet.record?.id],
  );

  // 编辑态员工选择器禁用，但仍要回显已知姓名而不是原始 GUID；ComboboxField 的 options 当
  // "种子"用，与 loadOptions 的远程结果按 value 合并（见 use-combobox-options.ts）。
  const employeeSeed =
    sheet.record?.employeeId != null
      ? [{ value: sheet.record.employeeId, label: sheet.record.employeeName || sheet.record.employeeId }]
      : [];

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Assignments")}</h1>
      <p className="text-muted-foreground text-sm">{L("App::AssignmentsDesc")}</p>

      <Tabs defaultValue="list" className="space-y-4">
        <TabsList>
          <TabsTrigger value="list">{L("App::AssignmentsTabList")}</TabsTrigger>
          <TabsTrigger value="pending">{L("App::AssignmentsTabPending")}</TabsTrigger>
        </TabsList>

        <TabsContent value="pending">
          <PendingTab
            departmentOptions={departmentOptions}
            onCreateManual={openCreateFor}
            onInspect={setInspectEmployeeId}
          />
        </TabsContent>

        <TabsContent value="list">
      <t.Table>
        <t.QueryForm>
          <t.queryForm.AppField name="EmployeeId">
            {(field) => (
              <field.ComboboxField
                label={L("App::AssignmentEmployee")}
                loadOptions={loadEmployeeOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="AttendanceGroupId">
            {(field) => (
              <field.ComboboxField
                label={L("App::AssignmentGroup")}
                options={groupOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="DepartmentId">
            {(field) => (
              <field.ComboboxField
                label={L("App::AssignmentDepartment")}
                options={departmentOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="Source">
            {(field) => (
              <field.SelectField
                label={L("App::AssignmentSource")}
                options={[
                  { value: "", label: L("App::All") },
                  { value: "0", label: L("App::AssignmentSource:Manual") },
                  { value: "1", label: L("App::AssignmentSource:DepartmentRule") },
                  { value: "2", label: L("App::AssignmentSource:DefaultGroup") },
                  { value: "3", label: L("App::AssignmentSource:TagRule") },
                  { value: "4", label: L("App::AssignmentSource:Roster") },
                  { value: "5", label: L("App::AssignmentSource:WeComRule") },
                ]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="ActiveOn">
            {(field) => <field.DateField label={L("App::AssignmentActiveOn")} />}
          </t.queryForm.AppField>
        </t.QueryForm>

        {/* useAbpSheet 的「新增」是内建 primary 按钮，一个视图至多一个 primary，
            批量分配因此降为 secondary（outline），提交前另有浏览器确认兜底见 submitBatch。 */}
        <t.Toolbar>
          <PermissionGuard policy={AttendancePermissions.Assignments.Create}>
            <Button type="button" variant="outline" size="sm" onClick={() => setBatchOpen(true)}>
              {L("App::AssignmentBatch")}
            </Button>
          </PermissionGuard>
        </t.Toolbar>
      </t.Table>
        </TabsContent>
      </Tabs>

      <sheet.Sheet>
        <sheet.form.AppForm>
          <sheet.form.FormErrors />
        </sheet.form.AppForm>

        <sheet.form.AppField name="employeeId">
          {(field) => (
            <field.ComboboxField
              label={L("App::AssignmentEmployee")}
              description={sheet.mode === "edit" ? L("App::AssignmentEmployeeLocked") : undefined}
              required
              options={employeeSeed}
              loadOptions={loadEmployeeOptions}
              disabled={sheet.readOnly || sheet.mode === "edit"}
            />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="attendanceGroupId">
          {(field) => (
            <field.SelectField
              label={L("App::AssignmentGroup")}
              required
              options={sheetGroupOptions}
              disabled={sheet.readOnly}
            />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="effectiveDate">
          {(field) => (
            <field.DateField
              label={L("App::AssignmentEffectiveDate")}
              required
              disabled={sheet.readOnly}
            />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="expiryDate">
          {(field) => (
            <field.DateField
              label={L("App::AssignmentExpiryDate")}
              description={L("App::AssignmentExpiryHint")}
              disabled={sheet.readOnly}
            />
          )}
        </sheet.form.AppField>

        {/* 覆盖基准日只在所选考勤组有相位（大小周/循环）时才有意义，周排组没有相位、字段不显示。 */}
        <sheet.form.Subscribe selector={(state) => state.values.attendanceGroupId}>
          {(attendanceGroupId) => {
            const anchor = assignmentAnchorVisibility(groupWorkPatternTypes.get(attendanceGroupId));
            if (!anchor.visible) return null;
            return (
              <sheet.form.AppField name="anchorDate">
                {(field) => (
                  <field.DateField
                    label={L(
                      anchor.isMondayOnly
                        ? "App::AssignmentAnchorOverrideMonday"
                        : "App::AssignmentAnchorOverrideDate",
                    )}
                    description={L(anchor.hintKey)}
                    disabled={sheet.readOnly}
                  />
                )}
              </sheet.form.AppField>
            );
          }}
        </sheet.form.Subscribe>

        {!sheet.readOnly && overriddenRules.length > 0 && (
          <div className="flex gap-2 rounded-md border border-status-warning/30 bg-status-warning/10 p-3 text-sm">
            <TriangleAlert width={16} height={16} className="mt-0.5 shrink-0 text-status-warning" />
            <div className="space-y-1">
              <p>{L("App::AssignmentOverridesRuleWarning")}</p>
              <ul className="space-y-0.5 text-muted-foreground">
                {overriddenRules.map((item) => (
                  <li key={item.id} className="flex flex-wrap items-center gap-1">
                    <GroupCell id={item.attendanceGroupId} />
                    <span aria-hidden>·</span>
                    <span className="tabular-nums">
                      {formatPeriod(item.effectiveDate, item.expiryDate, L("App::AssignmentNoExpiry"))}
                    </span>
                  </li>
                ))}
              </ul>
            </div>
          </div>
        )}
      </sheet.Sheet>

      <EmployeeAssignmentsSheet
        employeeId={inspectEmployeeId}
        open={inspectEmployeeId !== undefined}
        onOpenChange={(open) => {
          if (!open) setInspectEmployeeId(undefined);
        }}
      />

      {batchOpen && (
        <BatchDialog
          open={batchOpen}
          onOpenChange={setBatchOpen}
          groupOptions={groupOptions}
          groupWorkPatternTypes={groupWorkPatternTypes}
          submit={submitBatch}
        />
      )}

      <AlertDialog
        open={deleteTarget !== null}
        onOpenChange={(open) => {
          if (!open) setDeleteTarget(null);
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("Crud:DeleteConfirmTitle")}</AlertDialogTitle>
            <AlertDialogDescription>{L("Crud:DeleteConfirmBody")}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => deleteTarget?.id && deleteAssignment.mutate({ id: deleteTarget.id })}
            >
              {L("Crud:Delete")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
