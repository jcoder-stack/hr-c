import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useStore } from "@tanstack/react-form";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { ListTree, Pencil, Unlink, UserMinus, UserPlus } from "lucide-react";
import { useCallback, useState } from "react";
import { z } from "zod";
import { toast } from "sonner";
import {
  getGetApiAttendanceEmployeesQueryKey,
  useGetApiAttendanceEmployees,
  usePutApiAttendanceEmployeesId,
} from "@/api/endpoints/employee/employee";
import type {
  JcStackAttendanceDirectoryEmployeeDepartmentDto,
  JcStackAttendanceDirectoryEmployeeDto,
  JcStackAttendanceDirectoryEmploymentSpanDto,
} from "@/api/models";
import { JcStackAttendanceDirectoryExternalIdProvider } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns, dateOnly } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useGetApiAttendanceEmployeeTagsByEmployees } from "@/api/endpoints/employee-tag/employee-tag";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { EmployeeAssignmentsSheet } from "@/components/attendance/employee-assignments-sheet";
import { useDepartmentOptions } from "@/components/attendance/lookups";
import { useAppForm } from "@/components/form/form-hook";
import { SheetForm } from "@/components/form/sheet-form";
import { Combobox } from "@/components/combobox/combobox";
import { Button } from "@/components/ui/button";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import { TerminateDialog } from "@/routes/_layout/_authed/periods/$code/-terminate-dialog";
import { formatSpan, spanCountBadge } from "@/routes/_layout/_authed/employees/-employments";
import { PayTypeDialog } from "@/routes/_layout/_authed/employees/-pay-type-dialog";
import { RehireDialog } from "@/routes/_layout/_authed/employees/-rehire-dialog";
import { EmployeeArchive } from "@/routes/_layout/_authed/employees/-employee-sheet";
import { UnbindDialog } from "@/routes/_layout/_authed/employees/-unbind-dialog";
import {
  canUnbindWecomAccount,
  createEmployeeSchema,
  departmentLeafText,
  departmentPathText,
  EMPLOYEE_STATUS_KEYS,
  EMPTY_VALUES,
  toInput,
  toValues,
} from "@/routes/_layout/_authed/employees/-employee-form";

/** 深链预填列表的「搜索姓名或工号」框（对应后端 Filter），如配置异常页的「不在当月花名册」。 */
const employeeSearchSchema = z.object({
  filter: z.string().optional(),
});

export const Route = createFileRoute("/_layout/_authed/employees/")({
  beforeLoad: requirePermission(AttendancePermissions.Employees.Default),
  validateSearch: employeeSearchSchema,
  component: EmployeesRoute,
});

const employeeService = createCrudService({
  useList: useGetApiAttendanceEmployees,
  listKey: getGetApiAttendanceEmployeesQueryKey,
  policy: AttendancePermissions.Employees.Default,
});

const EMPLOYEE_LEFT = 1;

function EmployeeStatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  const key = EMPLOYEE_STATUS_KEYS[props.status ?? 0];
  return (
    <StatusBadge status={props.status === EMPLOYEE_LEFT ? "neutral" : "success"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

/** 姓名下一行带档案号、工号（有的才写）：两个编号单占一列时多数格子是空的。 */
function EmployeeNameCell(props: { name?: string | null; archiveNo?: string | null; employeeNo?: string | null }) {
  const L = useLocalization();
  const ids = [
    props.archiveNo ? `${L("App::EmployeeArchiveNo")} ${props.archiveNo}` : null,
    props.employeeNo ? `${L("App::EmployeeNo")} ${props.employeeNo}` : null,
  ].filter(Boolean);
  return (
    <div className="min-w-0 space-y-0.5">
      <div className="font-medium">{props.name || "—"}</div>
      {ids.length > 0 ? <div className="text-sm text-muted-foreground tabular-nums">{ids.join(" · ")}</div> : null}
    </div>
  );
}

/** 入职日期是当前一段的入职日；多段任职时旁边挂段数，点开看全部。 */
function HireDateCell(props: { hireDate?: string | null; spans?: JcStackAttendanceDirectoryEmploymentSpanDto[] | null }) {
  const L = useLocalization();
  const count = spanCountBadge(props.spans);
  return (
    <span className="inline-flex items-center gap-2 tabular-nums">
      {dateOnly(props.hireDate ?? undefined)}
      {count ? (
        <Popover>
          <PopoverTrigger asChild>
            <button
              type="button"
              // 行可点开档案，段数浮层自己吃掉点击，免得同时打开抽屉
              onClick={(event) => event.stopPropagation()}
              className="rounded-md border bg-muted px-2 py-0.5 text-sm hover:bg-accent"
            >
              {L("App::EmploymentSpanCount", String(count))}
            </button>
          </PopoverTrigger>
          <PopoverContent className="w-auto space-y-1 text-sm" onClick={(event) => event.stopPropagation()}>
            <p className="font-medium">{L("App::EmploymentSpans")}</p>
            {props.spans!.map((s, i) => (
              <p key={i} className="tabular-nums text-muted-foreground">
                {formatSpan(s, L("App::EmploymentOngoing"))}
              </p>
            ))}
          </PopoverContent>
        </Popover>
      ) : null}
    </span>
  );
}

function LeaveDateCell(props: { leaveDate?: string | null; inferred?: boolean }) {
  const L = useLocalization();
  return (
    <span className="tabular-nums">
      {dateOnly(props.leaveDate ?? undefined)}
      {props.inferred ? (
        <span className="block text-xs text-muted-foreground">{L("App::LeaveInferred")}</span>
      ) : null}
    </span>
  );
}

/** 企微快照字段只读展示，宽度紧张时截断，靠 title 补全文。 */
function ExternalTextCell(props: { value: string | null | undefined }) {
  const text = props.value ?? "";
  return (
    <span className="block max-w-40 truncate" title={text || undefined}>
      {text}
    </span>
  );
}

/** 推断的离职日期还没确认，HR 可以直接登记准确日期覆盖它。 */
const canRegisterLeave = (employee: JcStackAttendanceDirectoryEmployeeDto) =>
  employee.status !== EMPLOYEE_LEFT || employee.isLeaveInferred === true;

const col = createAbpColumns<JcStackAttendanceDirectoryEmployeeDto>();

function DepartmentLeafCell(props: {
  departments: JcStackAttendanceDirectoryEmployeeDepartmentDto[] | null | undefined;
  fallback: string | null | undefined;
}) {
  const L = useLocalization();
  const { text, title } = departmentLeafText(props.departments, props.fallback, (n) =>
    L("App::EmployeeDepartmentsMore", n),
  );
  return (
    <span className="block max-w-56 truncate" title={title}>
      {text}
    </span>
  );
}

const columns = [
  col.text("name", "App::EmployeeName", {
    cell: ({ row }) => (
      <EmployeeNameCell
        name={row.original.name}
        archiveNo={row.original.archiveNo}
        employeeNo={row.original.employeeNo}
      />
    ),
  }),
  col.display({
    id: "department",
    header: columnHeader("App::EmployeeDepartment"),
    cell: ({ row }) => (
      <DepartmentLeafCell departments={row.original.departments} fallback={row.original.departmentName} />
    ),
    enableSorting: false,
  }),
  col.display({
    id: "title",
    header: columnHeader("App::EmployeeTitle"),
    cell: ({ row }) => <ExternalTextCell value={row.original.title || "—"} />,
    enableSorting: false,
  }),
  col.display({
    id: "status",
    header: columnHeader("App::EmployeeStatus"),
    cell: ({ row }) => <EmployeeStatusCell status={row.original.status} />,
    enableSorting: false,
  }),
  col.date("hireDate", "App::EmployeeHireDate", {
    cell: ({ row }) => <HireDateCell hireDate={row.original.hireDate} spans={row.original.employments} />,
  }),
  col.date("leaveDate", "App::EmployeeLeaveDate", {
    cell: ({ row }) => <LeaveDateCell leaveDate={row.original.leaveDate} inferred={row.original.isLeaveInferred} />,
  }),
  col.display({
    id: "rosterGroupName",
    header: columnHeader("App::EmployeeRosterGroup"),
    cell: ({ row }) => <ExternalTextCell value={row.original.rosterGroupName} />,
    enableSorting: false,
  }),
  col.text("employeeNo", "App::EmployeeNo"),
  col.text("archiveNo", "App::EmployeeArchiveNo"),
  col.display({
    id: "externalGroupName",
    header: columnHeader("App::EmployeeExternalGroup"),
    cell: ({ row }) => <ExternalTextCell value={row.original.externalGroupName} />,
    enableSorting: false,
  }),
  col.display({
    id: "externalShiftText",
    header: columnHeader("App::EmployeeExternalShift"),
    cell: ({ row }) => <ExternalTextCell value={row.original.externalShiftText} />,
    enableSorting: false,
  }),
];

/** 编号已并进姓名格；企微两列只供对照。默认收起，需要时从「列」菜单打开。 */
const TABLE_OPTIONS = {
  initialState: {
    columnVisibility: { employeeNo: false, archiveNo: false, externalGroupName: false, externalShiftText: false },
  },
};

/** 姓名格是姓名加编号两行，标准 40px 行高会把上下行挤在一起；这张表单独声明成 56px。 */
const tallRow = () => ({ className: "[&>td]:!h-14" });

/** 状态快捷筛选：空串是「全部」，ToggleGroup 再次点中当前项会发空串，所以「全部」用哨兵值。 */
const STATUS_ALL = "all";

/** `useAbpTable` 的搜索状态只在挂载时播种；按 search 派生 `key`，深链变化时重新挂载。 */
function EmployeesRoute() {
  const { filter } = Route.useSearch();
  return <EmployeesPage key={filter ?? ""} initialFilter={filter} />;
}

function EmployeesPage(props: { initialFilter?: string }) {
  const L = useLocalization();
  const showBackendError = useBackendErrorToast();
  const can = usePermissionChecker();
  const canUpdate = can(AttendancePermissions.Employees.Update);
  // 分配与规则是另一块权限，员工页只借它的抽屉，不新增权限常量。
  const canViewAssignments = can(AttendancePermissions.Assignments.Default);
  const canTerminate = can(AttendancePermissions.Employees.Terminate);
  const canBind = can(AttendancePermissions.Employees.BindAccount);
  const queryClient = useQueryClient();
  const departmentOptions = useDepartmentOptions();

  const [editing, setEditing] = useState<JcStackAttendanceDirectoryEmployeeDto | null>(null);
  const [inspectEmployeeId, setInspectEmployeeId] = useState<string | undefined>(undefined);
  const [terminating, setTerminating] = useState<JcStackAttendanceDirectoryEmployeeDto | null>(null);
  const [rehiring, setRehiring] = useState<JcStackAttendanceDirectoryEmployeeDto | null>(null);
  const [adjustingPayType, setAdjustingPayType] = useState(false);
  const [unbinding, setUnbinding] = useState<JcStackAttendanceDirectoryEmployeeDto | null>(null);
  // defaultValues 必须由 state 驱动:Sheet 关闭时 SheetContent 连同里面的 AppField 一起卸载,
  // 重开时字段是全新挂载,读的是 useAppForm 的 defaultValues 而非 reset 过的 store 值,
  // 稳定常量 EMPTY_VALUES 会让字段重新挂载后又读回空值。用法与 use-abp-sheet.tsx 的
  // formDefaults 一致：state 与 form.reset 都要跟着 openEdit 一起更新。
  const [formDefaults, setFormDefaults] = useState(EMPTY_VALUES);

  const update = usePutApiAttendanceEmployeesId({
    mutation: {
      onSuccess: () => {
        setEditing(null);
        void queryClient.invalidateQueries({ queryKey: employeeService.listKey() });
        toast.success(L("App::EmployeeSaved"));
      },
      onError: (error) => {
        showBackendError(error);
      },
    },
  });

  const form = useAppForm({
    defaultValues: formDefaults,
    validators: { onSubmit: createEmployeeSchema() },
    onSubmit: async ({ value }) => {
      if (!current?.id) return;
      await update.mutateAsync({ id: current.id, data: toInput(value, current) });
    },
  });

  const openEdit = useCallback(
    (record: JcStackAttendanceDirectoryEmployeeDto) => {
      const values = toValues(record);
      setFormDefaults(values);
      form.reset(values);
      setEditing(record);
    },
    [form],
  );

  // 引用必须稳定：进 AbpTable 的 columns memo 依赖，内联箭头会让列模型每渲染重建。
  // 全部无权限时整体返回 null：RowActionsMenu 只看 extraItems 是否非空，
  // 子项全假的 Fragment 仍是真值，会开出一个空菜单。
  const rowMenu = useCallback(
    (record: JcStackAttendanceDirectoryEmployeeDto) => {
      const canUnbind = canUnbindWecomAccount(canBind, record.externalIds);
      if (!canUpdate && !canViewAssignments && !canTerminate && !canUnbind) return null;
      return (
        <>
          {canUpdate && (
            <DropdownMenuItem onSelect={() => openEdit(record)}>
              <Pencil width={14} height={14} />
              {L("Form:Edit")}
            </DropdownMenuItem>
          )}
          {canViewAssignments && (
            <DropdownMenuItem onSelect={() => setInspectEmployeeId(record.id)}>
              <ListTree width={14} height={14} />
              {L("App::EmployeeAssignmentsView")}
            </DropdownMenuItem>
          )}
          {canTerminate && canRegisterLeave(record) && (
            <DropdownMenuItem onSelect={() => setTerminating(record)}>
              <UserMinus width={14} height={14} />
              {L("App::RegisterLeaveDate")}
            </DropdownMenuItem>
          )}
          {canTerminate && record.status === EMPLOYEE_LEFT && (
            <DropdownMenuItem onSelect={() => setRehiring(record)}>
              <UserPlus width={14} height={14} />
              {L("App::RegisterRehire")}
            </DropdownMenuItem>
          )}
          {canUnbind && (
            <DropdownMenuItem onSelect={() => setUnbinding(record)}>
              <Unlink width={14} height={14} />
              {L("App::EmployeeUnbind")}
            </DropdownMenuItem>
          )}
        </>
      );
    },
    [canUpdate, canViewAssignments, canTerminate, canBind, L, openEdit],
  );

  const t = useAbpTable(employeeService, {
    columns,
    query: { defaults: { DepartmentId: "", Status: "" } },
    initialFilter: props.initialFilter,
    // 点行即打开档案，与菜单里的「编辑」同一个抽屉；没有改员工的权限时与原来一样不开
    row: { menu: rowMenu, click: canUpdate ? openEdit : false },
    tableOptions: TABLE_OPTIONS,
  });

  // 抽屉打开期间登记离职、解绑等会让列表重取：档案跟着列表里的新数据走，不显示打开那一刻的旧状态。
  const current = editing
    ? (t.source.listQuery.data?.items?.find((item) => item.id === editing.id) ?? editing)
    : null;

  const status = useStore(t.queryForm.store, (state) => state.values.Status);
  const departmentId = useStore(t.queryForm.store, (state) => state.values.DepartmentId);
  const applyFilter = (name: "Status" | "DepartmentId", value: string) => {
    t.queryForm.setFieldValue(name, value);
    void t.submitQuery();
  };

  // 标签只读展示：改标签统一回标签维护页，两个地方都能改，成员来源就说不清了
  const tagsQuery = useGetApiAttendanceEmployeeTagsByEmployees(
    { EmployeeIds: editing?.id ? [editing.id] : [] },
    { query: { enabled: editing?.id !== undefined } },
  );
  const tagNames = (tagsQuery.data?.items?.[0]?.tags ?? [])
    .map((tag) => tag.name ?? "")
    .filter(Boolean);

  const isDirty = useStore(form.store, (state) => state.isDirty);
  const currentCanUnbind = current ? canUnbindWecomAccount(canBind, current.externalIds) : false;
  const currentDepartment = current
    ? departmentPathText(current.departments, current.departmentName, (n) => L("App::EmployeeDepartmentsMore", n)).text
    : "";

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Employees")}</h1>

      <t.Table searchPlaceholder={L("App::EmployeeFilterHint")} rowProps={tallRow}>
        <t.Toolbar>
          <ToggleGroup
            type="single"
            variant="outline"
            size="sm"
            aria-label={L("App::EmployeeStatus")}
            value={status === "" ? STATUS_ALL : status}
            onValueChange={(next) => {
              if (next === "") return;
              applyFilter("Status", next === STATUS_ALL ? "" : next);
            }}
          >
            <ToggleGroupItem value={STATUS_ALL}>{L("App::All")}</ToggleGroupItem>
            <ToggleGroupItem value="0">{L(EMPLOYEE_STATUS_KEYS[0])}</ToggleGroupItem>
            <ToggleGroupItem value="1">{L(EMPLOYEE_STATUS_KEYS[1])}</ToggleGroupItem>
          </ToggleGroup>
          <div className="w-52">
            <Combobox
              value={departmentId === "" ? undefined : departmentId}
              onChange={(next) => applyFilter("DepartmentId", next ?? "")}
              options={departmentOptions}
              placeholder={L("App::EmployeeDepartmentAll")}
            />
          </div>
        </t.Toolbar>
      </t.Table>

      <EmployeeAssignmentsSheet
        employeeId={inspectEmployeeId}
        open={inspectEmployeeId !== undefined}
        onOpenChange={(open) => {
          if (!open) setInspectEmployeeId(undefined);
        }}
      />

      {/* 每次打开都是新挂载，日期不会带着上一个人的值 */}
      {terminating?.id ? (
        <TerminateDialog
          open
          onOpenChange={(open) => {
            if (!open) setTerminating(null);
          }}
          employeeId={terminating.id}
          employeeName={terminating.name ?? undefined}
          defaultLeaveDate=""
        />
      ) : null}
      {rehiring?.id ? (
        <RehireDialog
          open
          onOpenChange={(open) => {
            if (!open) setRehiring(null);
          }}
          employeeId={rehiring.id}
          employeeName={rehiring.name ?? undefined}
          leaveDate={dateOnly(rehiring.leaveDate ?? undefined) || undefined}
        />
      ) : null}
      {adjustingPayType && current?.id ? (
        <PayTypeDialog
          open
          onOpenChange={setAdjustingPayType}
          employee={current}
          onSaved={setEditing}
        />
      ) : null}
      {unbinding?.id ? (
        <UnbindDialog
          open
          onOpenChange={(open) => {
            if (!open) setUnbinding(null);
          }}
          employeeId={unbinding.id}
          account={
            unbinding.externalIds?.find(
              (item) => item.provider === JcStackAttendanceDirectoryExternalIdProvider.NUMBER_0,
            )?.value ?? ""
          }
        />
      ) : null}

      <SheetForm
        mode="edit"
        open={editing !== null}
        onOpenChange={(open) => {
          if (!open) setEditing(null);
        }}
        title={current?.name ?? ""}
        titleAdornment={current ? <EmployeeStatusCell status={current.status} /> : undefined}
        subtitle={currentDepartment || undefined}
        headerActions={
          current && (canViewAssignments || canTerminate) ? (
            <>
              {canViewAssignments && (
                <Button type="button" variant="outline" size="sm" onClick={() => setInspectEmployeeId(current.id)}>
                  <ListTree width={14} height={14} />
                  {L("App::EmployeeAssignmentsView")}
                </Button>
              )}
              {canTerminate && canRegisterLeave(current) && (
                <Button type="button" variant="outline" size="sm" onClick={() => setTerminating(current)}>
                  <UserMinus width={14} height={14} />
                  {L("App::RegisterLeaveDate")}
                </Button>
              )}
              {canTerminate && current.status === EMPLOYEE_LEFT && (
                <Button type="button" variant="outline" size="sm" onClick={() => setRehiring(current)}>
                  <UserPlus width={14} height={14} />
                  {L("App::RegisterRehire")}
                </Button>
              )}
            </>
          ) : undefined
        }
        onSubmit={() => {
          void form.handleSubmit();
        }}
        pending={update.isPending}
        dirty={isDirty}
      >
        <form.AppForm>
          <form.FormErrors />
        </form.AppForm>
        <form.AppField name="employeeNo">
          {(field) => <field.TextField label={L("App::EmployeeNo")} description={L("App::EmployeeNoHint")} />}
        </form.AppField>

        {current && (
          <div className="space-y-4">
            <EmployeeArchive
              employee={current}
              tagNames={tagNames}
              onAdjustPayType={canUpdate ? () => setAdjustingPayType(true) : undefined}
              onUnbind={currentCanUnbind ? () => setUnbinding(current) : undefined}
              showGroupHint={canViewAssignments}
            />
          </div>
        )}
      </SheetForm>
    </section>
  );
}
