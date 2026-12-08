import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useStore } from "@tanstack/react-form";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { Pencil, Trash2 } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getGetApiAttendanceDepartmentsQueryKey,
  useDeleteApiAttendanceDepartmentsId,
  useGetApiAttendanceDepartments,
  usePutApiAttendanceDepartmentsId,
} from "@/api/endpoints/department/department";
import type { ListResultDtoOfDepartmentDto } from "@/api/models";
import {
  putApiAttendanceDepartmentsIdBody,
  putApiAttendanceDepartmentsIdBodyCodeMax,
} from "@/api/schemas/department/department";
import { requirePermission } from "@/auth";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import {
  type DepartmentNodeData,
  toDepartmentTreeNodes,
} from "@/components/attendance/department-tree";
import { useAppForm } from "@/components/form/form-hook";
import { SheetForm } from "@/components/form/sheet-form";
import { Tree } from "@/components/tree/tree";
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
import { Field, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { AttendancePermissions } from "@/permissions";

export const Route = createFileRoute("/_layout/_authed/departments/")({
  beforeLoad: requirePermission(AttendancePermissions.Departments.Default),
  component: DepartmentsPage,
});

/** 部门的名称与层级来自企微花名册，界面只维护编码。 */
interface DepartmentFormValues {
  code: string;
}

const EMPTY_VALUES: DepartmentFormValues = { code: "" };

const departmentSchema = putApiAttendanceDepartmentsIdBody.extend({
  code: z.string().max(putApiAttendanceDepartmentsIdBodyCodeMax),
});

function ReadonlyInput(props: { id: string; label: string; value: string }) {
  return (
    <Field>
      <FieldLabel htmlFor={props.id}>{props.label}</FieldLabel>
      <Input id={props.id} value={props.value} disabled readOnly />
    </Field>
  );
}

function DepartmentsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const canUpdate = can(AttendancePermissions.Departments.Update);
  const canDelete = can(AttendancePermissions.Departments.Delete);
  const queryClient = useQueryClient();

  const [editing, setEditing] = useState<DepartmentNodeData | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<DepartmentNodeData | null>(null);
  // defaultValues 由 state 驱动：Sheet 关闭时字段卸载，重开时读的是 defaultValues 而非 reset 过的值。
  const [formDefaults, setFormDefaults] = useState(EMPTY_VALUES);

  const departmentsQuery = useGetApiAttendanceDepartments<ListResultDtoOfDepartmentDto>();

  const nodeData = useMemo<DepartmentNodeData[]>(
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

  const showError = useBackendErrorToast();

  const update = usePutApiAttendanceDepartmentsId({
    mutation: {
      onSuccess: () => {
        setEditing(null);
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceDepartmentsQueryKey(),
        });
        toast.success(L("Crud:Saved"));
      },
      onError: showError,
    },
  });

  const form = useAppForm({
    defaultValues: formDefaults,
    validators: { onSubmit: departmentSchema },
    onSubmit: async ({ value }) => {
      if (!editing) return;
      await update.mutateAsync({
        id: editing.id,
        data: { code: value.code === "" ? undefined : value.code },
      });
    },
  });
  const isDirty = useStore(form.store, (state) => state.isDirty);

  const openEdit = useCallback(
    (item: DepartmentNodeData) => {
      const values = { code: item.code ?? "" };
      setFormDefaults(values);
      form.reset(values);
      setEditing(item);
    },
    [form],
  );

  const renderLabel = useCallback(
    (item: DepartmentNodeData) => (
      <div className="flex items-center gap-2">
        <span>{item.name}</span>
        {item.code && <span className="text-xs text-muted-foreground">{item.code}</span>}
        <span className="ml-2 flex items-center gap-0.5">
          {canUpdate && (
            <Button
              type="button"
              variant="ghost"
              size="icon"
              aria-label={L("Form:Edit")}
              onClick={() => openEdit(item)}
            >
              <Pencil width={14} height={14} />
            </Button>
          )}
          {canDelete && (
            <Button
              type="button"
              variant="ghost"
              size="icon"
              aria-label={L("Crud:Delete")}
              onClick={() => setDeleteTarget(item)}
            >
              <Trash2 width={14} height={14} />
            </Button>
          )}
        </span>
      </div>
    ),
    [canUpdate, canDelete, L, openEdit],
  );

  const treeNodes = useMemo(
    () => toDepartmentTreeNodes(nodeData, renderLabel),
    [nodeData, renderLabel],
  );

  const parentName = useMemo(() => {
    if (!editing?.parentId) return L("App::DepartmentParentNone");
    return nodeData.find((item) => item.id === editing.parentId)?.name ?? "—";
  }, [editing, nodeData, L]);

  const deleteDepartment = useDeleteApiAttendanceDepartmentsId({
    mutation: {
      onSuccess: () => {
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceDepartmentsQueryKey(),
        });
        toast.success(L("App::DepartmentDeleted"));
        setDeleteTarget(null);
      },
      onError: showError,
    },
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Departments")}</h1>

      <div className="rounded-lg border bg-card p-4">
        <Tree nodes={treeNodes} />
      </div>

      <SheetForm
        mode="edit"
        open={editing !== null}
        onOpenChange={(open) => {
          if (!open) setEditing(null);
        }}
        // 以部门名称领衔，编码是第二个标识，放副标题。
        title={editing?.name ?? ""}
        subtitle={editing?.code || undefined}
        onSubmit={() => {
          void form.handleSubmit();
        }}
        pending={update.isPending}
        dirty={isDirty}
      >
        <form.AppForm>
          <form.FormErrors />
        </form.AppForm>

        <form.AppField name="code">
          {(field) => <field.TextField label={L("App::DepartmentCode")} />}
        </form.AppField>

        {editing && (
          <>
            <p className="text-xs text-muted-foreground">{L("App::DepartmentRosterReadonly")}</p>
            <ReadonlyInput
              id="department-name"
              label={L("App::DepartmentName")}
              value={editing.name}
            />
            <ReadonlyInput id="department-parent" label={L("App::DepartmentParent")} value={parentName} />
          </>
        )}
      </SheetForm>

      <AlertDialog
        open={deleteTarget !== null}
        onOpenChange={(open) => {
          if (!open) setDeleteTarget(null);
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("Crud:DeleteConfirmTitle")}</AlertDialogTitle>
            <AlertDialogDescription>
              {deleteTarget && L("App::DepartmentDeleteConfirm", deleteTarget.name)}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => deleteTarget && deleteDepartment.mutate({ id: deleteTarget.id })}
            >
              {L("Crud:Delete")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
