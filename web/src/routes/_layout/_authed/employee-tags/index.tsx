import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import {
  getGetApiAttendanceEmployeeTagsQueryKey,
  useDeleteApiAttendanceEmployeeTagsId,
  useGetApiAttendanceEmployeeTags,
  usePostApiAttendanceEmployeeTags,
  usePutApiAttendanceEmployeeTagsId,
} from "@/api/endpoints/employee-tag/employee-tag";
import type { JcStackAttendanceDirectoryEmployeeTagDto } from "@/api/models";
import { requirePermission } from "@/auth";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { type AbpTableRowConfig, useAbpTable } from "@/components/abp/table/use-abp-table";
import { FormCard } from "@/components/form/form-card";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import {
  createTagSchema,
  EMPTY_TAG_VALUES,
  isReadOnlyTag,
  toInput,
  toValues,
} from "@/routes/_layout/_authed/employee-tags/-tag-form";
import { TagMembersTab } from "@/routes/_layout/_authed/employee-tags/-tag-members";

export const Route = createFileRoute("/_layout/_authed/employee-tags/")({
  beforeLoad: requirePermission(AttendancePermissions.EmployeeTags.Default),
  component: EmployeeTagsPage,
});

function useEmployeeTagList(params: ListParams) {
  const query = useGetApiAttendanceEmployeeTags({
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

const employeeTagService = createCrudService({
  useList: useEmployeeTagList,
  useCreate: usePostApiAttendanceEmployeeTags,
  useUpdate: usePutApiAttendanceEmployeeTagsId,
  useDelete: useDeleteApiAttendanceEmployeeTagsId,
  listKey: getGetApiAttendanceEmployeeTagsQueryKey,
  policy: AttendancePermissions.EmployeeTags.Default,
  supportsFilter: true,
});

/** 后端枚举按序号下发，序号即词条后缀的下标，顺序不能调。 */
const TAG_SOURCE_KEYS: Record<number, string> = {
  0: "App::TagSourceManual",
  1: "App::TagSourceWeCom",
};

const col = createAbpColumns<JcStackAttendanceDirectoryEmployeeTagDto>();
const columns = [
  col.text("name", "App::TagName"),
  col.display({
    id: "memberCount",
    header: columnHeader("App::TagMemberCount"),
    cell: ({ row }) => row.original.memberCount ?? 0,
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.display({
    id: "ruleCount",
    header: columnHeader("App::TagRuleCount"),
    cell: ({ row }) => row.original.ruleCount ?? 0,
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.enum("source", "App::TagSource", { map: TAG_SOURCE_KEYS, enableSorting: false }),
  col.bool("isActive", "App::TagActive"),
  col.text("description", "App::TagDescription"),
];

// 企微标签后端拒删（`EnsureEditable`），删除项不给出来
const row: AbpTableRowConfig<JcStackAttendanceDirectoryEmployeeTagDto> = {
  canDelete: (tag) => !isReadOnlyTag(tag),
};

function EmployeeTagsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();

  const sheet = useAbpSheet(employeeTagService, {
    emptyValues: EMPTY_TAG_VALUES,
    toValues,
    toCreate: toInput,
    toUpdate: toInput,
    schema: () => createTagSchema(L),
    title: (mode, record) =>
      mode === "create" ? L("App::EmployeeTagCreateTitle") : (record?.name ?? ""),
    // 标题只有一个标签名太空；副标题给出它现在管着多少人、被几条规则引用，正是建规则前要看的两个数
    subtitle: (mode, record) =>
      mode === "create"
        ? undefined
        : `${L("App::TagPeopleCovered", record?.memberCount ?? 0)} · ${L("App::TagUsedByRules", record?.ruleCount ?? 0)}`,
  });

  const t = useAbpTable(employeeTagService, { columns, row, onOpen: sheet.open });

  const record = sheet.record;
  const readOnlyTag = isReadOnlyTag(record);
  const showMembers = sheet.mode !== "create" && record?.id !== undefined;

  const tagFields = (
    <>
      <sheet.form.AppForm>
        <sheet.form.FormErrors />
      </sheet.form.AppForm>

      <FormCard
        title={L("App::TagBasics")}
        description={readOnlyTag ? L("App::TagSourceWeComReadOnly") : undefined}
      >
        {/* 抽屉为成员表撑到 xl，卡片跟着吃满宽度（限宽会在右边留下一块空白，比拉宽更像没做完）。
            一行「键 / 值」在这个宽度下会把标签和值拉开近千像素，所以分两列：每对靠在一起，
            值仍各自排成一条竖线。说明不跨列——跨了值又会被推到最右边，和上一行对不齐。 */}
        <div className="grid gap-x-8 md:grid-cols-2">
          <sheet.form.AppField name="name">
            {(field) => (
              <field.TextField
                label={L("App::TagName")}
                required
                disabled={sheet.readOnly || readOnlyTag}
              />
            )}
          </sheet.form.AppField>

          <sheet.form.AppField name="isActive">
            {(field) => (
              <field.SwitchField
                label={L("App::TagActive")}
                disabled={sheet.readOnly || readOnlyTag}
              />
            )}
          </sheet.form.AppField>

          <sheet.form.AppField name="description">
            {(field) => (
              <field.TextareaField
                label={L("App::TagDescription")}
                disabled={sheet.readOnly || readOnlyTag}
              />
            )}
          </sheet.form.AppField>
        </div>
      </FormCard>
    </>
  );

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::EmployeeTags")}</h1>

      <t.Table />

      <sheet.Sheet size={showMembers ? "xl" : undefined}>
        {showMembers && record?.id ? (
          <Tabs defaultValue="tag">
            <TabsList>
              <TabsTrigger value="tag">{L("App::TagBasics")}</TabsTrigger>
              <TabsTrigger value="members">{L("App::TagMembers")}</TabsTrigger>
            </TabsList>
            <TabsContent value="tag" className="space-y-4">
              {tagFields}
            </TabsContent>
            <TabsContent value="members">
              {/* 成员点一下就落库，不跟着名称表单的编辑态走——否则会让人以为改完还要按「保存」 */}
              <TagMembersTab
                tagId={record.id}
                editable={can(AttendancePermissions.EmployeeTags.Update) && !readOnlyTag}
              />
            </TabsContent>
          </Tabs>
        ) : (
          tagFields
        )}
      </sheet.Sheet>
    </section>
  );
}
