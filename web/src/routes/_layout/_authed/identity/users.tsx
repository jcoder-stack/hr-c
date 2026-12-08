import { formatPersonName } from "@jcoder-stack/abp-react/i18n";
import { useCulture, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import { KeyRound } from "lucide-react";
import { lazy, Suspense, useCallback, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getApiIdentityUsersIdRoles,
  getGetApiIdentityUsersQueryKey,
  useDeleteApiIdentityUsersId,
  useGetApiIdentityUsers,
  useGetApiIdentityUsersAssignableRoles,
  usePostApiIdentityUsers,
  usePutApiIdentityUsersId,
} from "@/api/endpoints/user/user";
import type {
  VoloAbpIdentityIdentityUserCreateDto,
  VoloAbpIdentityIdentityUserDto,
  VoloAbpIdentityIdentityUserUpdateDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import type { ComboboxOption } from "@/components/combobox/use-combobox-options";
import { FormCard } from "@/components/form/form-card";
import { Button } from "@/components/ui/button";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { IdentityPermissions } from "@/permissions";

// 编辑/权限面板的重依赖（combobox、tree、accordion 等）按需加载：列表首屏不背这批模块。
const PermissionSheet = lazy(() =>
  import("@/components/abp/permission/permission-sheet").then((m) => ({
    default: m.PermissionSheet,
  })),
);

/** 用户 DTO 不带 roleNames，故 open() 需先 GET .../roles 再开 sheet。 */
export const Route = createFileRoute("/_layout/_authed/identity/users")({
  beforeLoad: requirePermission(IdentityPermissions.Users.Default),
  component: UsersPage,
});

const userService = createCrudService({
  useList: useGetApiIdentityUsers,
  useCreate: usePostApiIdentityUsers,
  useUpdate: usePutApiIdentityUsersId,
  useDelete: useDeleteApiIdentityUsersId,
  listKey: getGetApiIdentityUsersQueryKey,
  policy: IdentityPermissions.Users.Default,
});

interface UserFormValues {
  userName: string;
  email: string;
  name: string;
  surname: string;
  phoneNumber: string;
  password: string;
  isActive: boolean;
  roleNames: string[];
}

const EMPTY_VALUES: UserFormValues = {
  userName: "",
  email: "",
  name: "",
  surname: "",
  phoneNumber: "",
  password: "",
  isActive: true,
  roleNames: [],
};

/** 不能走默认 pick：roleNames 来自异步预取、password 必须回空（不回显）。 */
function toRecordValues(
  record: VoloAbpIdentityIdentityUserDto,
  roleNames: string[],
): UserFormValues {
  return {
    userName: record.userName ?? "",
    email: record.email ?? "",
    name: record.name ?? "",
    surname: record.surname ?? "",
    phoneNumber: record.phoneNumber ?? "",
    password: "",
    isActive: record.isActive ?? true,
    roleNames,
  };
}

/** 不能走默认 identity：可选字段空串归一为 undefined（不给后端发 `name: ""`）。 */
function toCreateInput(value: UserFormValues): VoloAbpIdentityIdentityUserCreateDto {
  return {
    userName: value.userName,
    email: value.email,
    name: value.name || undefined,
    surname: value.surname || undefined,
    phoneNumber: value.phoneNumber || undefined,
    password: value.password,
    isActive: value.isActive,
    roleNames: value.roleNames,
  };
}

/** 不能走默认 identity：edit 不渲染 password 字段（留空=不改）；value.password 恒为初始空串，
 *  故 update body 里永远不带 password，后端保持原密码不变；其余可选字段同 toCreateInput，
 *  空串归一为 undefined（不给后端发 `name: ""`）。 */
function toUpdateInput(value: UserFormValues): VoloAbpIdentityIdentityUserUpdateDto {
  return {
    userName: value.userName,
    email: value.email,
    name: value.name || undefined,
    surname: value.surname || undefined,
    phoneNumber: value.phoneNumber || undefined,
    isActive: value.isActive,
    roleNames: value.roleNames,
  };
}

/** 姓名顺序随文化而变（中日韩姓在前），`useCulture` 是 hook，只能在渲染期读。
 *  收进单元格组件后，列定义就不再依赖任何 hook，可以留在模块级。 */
function FullNameCell(props: { name?: string | null; surname?: string | null }) {
  const culture = useCulture();
  return <>{formatPersonName({ name: props.name, surname: props.surname, culture })}</>;
}

const col = createAbpColumns<VoloAbpIdentityIdentityUserDto>();
const columns = [
  col.text("userName", "AbpIdentity::UserName"),
  col.display({
    id: "fullName",
    header: columnHeader("Admin:FullName"),
    enableSorting: false,
    cell: ({ row }) => <FullNameCell name={row.original.name} surname={row.original.surname} />,
  }),
  col.text("email", "AbpIdentity::DisplayName:Email"),
  col.display({
    id: "isActive",
    header: columnHeader("AbpIdentity::DisplayName:IsActive"),
    enableSorting: false,
    cell: ({ row }) => <UserActiveBadge active={row.original.isActive} />,
  }),
];

/** 「启用 / 停用」而不是「是 / 否」：单看一个「是」不知道在答什么。 */
function UserActiveBadge(props: { active: boolean | undefined }) {
  const L = useLocalization();
  return (
    <StatusBadge status={props.active === false ? "neutral" : "success"}>
      {L(props.active === false ? "App::UserDisabled" : "App::UserEnabled")}
    </StatusBadge>
  );
}

function UsersPage() {
  const L = useLocalization();
  const culture = useCulture();
  const can = usePermissionChecker();
  const canManagePermissions = can(IdentityPermissions.Users.ManagePermissions);
  const [permissionsFor, setPermissionsFor] = useState<VoloAbpIdentityIdentityUserDto | null>(null);

  // 引用必须稳定：进 AbpTable 的 columns memo 依赖，内联箭头会让列模型每渲染重建（DEV 有 churn 告警）。
  const permissionMenuItem = useCallback(
    (row: VoloAbpIdentityIdentityUserDto) =>
      canManagePermissions ? (
        <DropdownMenuItem onSelect={() => setPermissionsFor(row)}>
          <KeyRound width={14} height={14} />
          {L("Admin:Permissions")}
        </DropdownMenuItem>
      ) : null,
    [canManagePermissions, L],
  );

  const sheet = useAbpSheet(userService, {
    emptyValues: EMPTY_VALUES,
    // 用户 DTO 不带 roleNames，view/edit 打开前先取一次当前角色再开 sheet；AbpTable 的 onOpen
    // 是 fire-and-forget，GET 失败必须在这里兜住提示并取消打开，否则用户只看到点击无响应。
    toValues: async (record, mode) => {
      let roleNames: string[] = [];
      if (record.id && mode !== "create") {
        try {
          const roles = await getApiIdentityUsersIdRoles(record.id);
          roleNames = (roles.items ?? [])
            .map((role) => role.name ?? "")
            .filter((name) => name.length > 0);
        } catch {
          toast.error(L("Crud:OperationFailed"));
          return null;
        }
      }
      return toRecordValues(record, roleNames);
    },
    toCreate: toCreateInput,
    toUpdate: toUpdateInput,
    schema: (mode) => {
      const isCreate = mode === "create";
      return z.object({
        userName: z.string().trim().min(1, L("Form:Required")),
        email: z
          .string()
          .trim()
          .min(1, L("Form:Required"))
          .pipe(z.email(L("Form:InvalidEmail"))),
        name: z.string(),
        surname: z.string(),
        phoneNumber: z.string(),
        password: isCreate ? z.string().trim().min(1, L("Form:Required")) : z.string(),
        isActive: z.boolean(),
        roleNames: z.array(z.string()),
      });
    },
    // 新建态给宾语；编辑/查看态以记录本身领衔，标识（邮箱）放副标题，让人确认自己在看哪一条。
    title: (mode, record) =>
      mode === "create" ? L("App::UserCreateTitle") : (record?.userName ?? ""),
    subtitle: (mode, record) => (mode === "create" ? undefined : (record?.email ?? undefined)),
  });

  const t = useAbpTable(userService, {
    columns,
    row: { menu: permissionMenuItem },
    onOpen: sheet.open,
  });

  // MultiCombobox 的角色候选项只在编辑态（create/edit）且有 Update 权限时才拉，防止 view 态
  // 或无权限用户触发一次注定被后端 403 的请求。
  const assignableRolesQuery = useGetApiIdentityUsersAssignableRoles({
    query: { enabled: t.source.can.update && sheet.mode !== undefined && sheet.mode !== "view" },
  });
  const roleOptions: ComboboxOption[] = (assignableRolesQuery.data?.items ?? []).map((role) => ({
    value: role.name ?? "",
    label: role.name ?? "",
  }));

  const rolesEditable = t.source.can.update && sheet.mode !== "view";
  const surnameFirst = /^(zh|ja|ko)/i.test(culture);

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("AbpIdentity::Users")}</h1>
      <t.Table searchPlaceholder={L("App::UserFilterHint")}>
        <t.BulkBar>
          <t.BulkDelete />
        </t.BulkBar>
      </t.Table>
      <sheet.Sheet
        titleAdornment={
          sheet.mode !== undefined && sheet.mode !== "create" ? (
            <UserActiveBadge active={sheet.record?.isActive} />
          ) : undefined
        }
        headerActions={
          canManagePermissions && sheet.mode !== undefined && sheet.mode !== "create" && sheet.record ? (
            <Button type="button" variant="outline" size="sm" onClick={() => setPermissionsFor(sheet.record ?? null)}>
              <KeyRound width={14} height={14} />
              {L("Admin:Permissions")}
            </Button>
          ) : undefined
        }
      >
        <sheet.form.AppForm>
          <sheet.form.FormErrors />
        </sheet.form.AppForm>

        <FormCard title={L("App::UserSectionAccount")} className="in-[dl]:space-y-0">
          <sheet.form.AppField name="userName">
            {(field) => (
              <field.TextField label={L("AbpIdentity::UserName")} required disabled={sheet.readOnly} />
            )}
          </sheet.form.AppField>

          <sheet.form.AppField name="email">
            {(field) => (
              <field.TextField
                label={L("AbpIdentity::DisplayName:Email")}
                type="email"
                required
                disabled={sheet.readOnly}
              />
            )}
          </sheet.form.AppField>

          {sheet.mode === "create" && (
            <sheet.form.AppField name="password">
              {(field) => <field.TextField label={L("AbpIdentity::Password")} type="password" required />}
            </sheet.form.AppField>
          )}

          {/* 角色决定这个人能做什么，和登录信息放一起、排在个人信息前面；角色会随业务增加，仍用可搜索的多选下拉 */}
          <sheet.form.AppField name="roleNames">
            {(field) => (
              <field.MultiComboboxField
                label={L("AbpIdentity::Roles")}
                options={roleOptions}
                editable={rolesEditable}
              />
            )}
          </sheet.form.AppField>
        </FormCard>

        <FormCard title={L("App::UserSectionProfile")} className="in-[dl]:space-y-0">
          {/* 中文姓在前：输入顺序跟读法一致 */}
          <div className="grid grid-cols-2 gap-3 in-[dl]:block">
            {(surnameFirst ? (["surname", "name"] as const) : (["name", "surname"] as const)).map((key) => (
              <div key={key} className="min-w-0">
                <sheet.form.AppField name={key}>
                  {(field) => (
                    <field.TextField
                      label={L(key === "name" ? "AbpIdentity::DisplayName:Name" : "AbpIdentity::Surname")}
                      disabled={sheet.readOnly}
                    />
                  )}
                </sheet.form.AppField>
              </div>
            ))}
          </div>

          <sheet.form.AppField name="phoneNumber">
            {(field) => (
              <field.TextField label={L("AbpIdentity::PhoneNumber")} disabled={sheet.readOnly} />
            )}
          </sheet.form.AppField>
        </FormCard>

        {/* 查看态的启用状态已在标题旁的徽章里 */}
        {!sheet.readOnly && (
          <sheet.form.AppField name="isActive">
            {(field) => (
              <field.SwitchField
                label={L("AbpIdentity::DisplayName:IsActive")}
                description={L("App::UserActiveHint")}
              />
            )}
          </sheet.form.AppField>
        )}
      </sheet.Sheet>
      {permissionsFor && (
        <Suspense fallback={null}>
          <PermissionSheet
            providerName="U"
            providerKey={permissionsFor.id ?? ""}
            open={permissionsFor !== null}
            onOpenChange={(open) => !open && setPermissionsFor(null)}
            title={`${L("Admin:Permissions")} · ${permissionsFor.userName ?? ""}`}
          />
        </Suspense>
      )}
    </section>
  );
}
