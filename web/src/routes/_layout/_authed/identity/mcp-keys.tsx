import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { Ban, Trash2 } from "lucide-react";
import { useCallback, useState } from "react";
import { getGetApiAttendanceMcpKeysQueryKey, useGetApiAttendanceMcpKeys } from "@/api/endpoints/mcp-key/mcp-key";
import type { JcStackAttendanceMcpKeysMcpKeyDto as McpKey } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { loadUserOptions } from "@/components/attendance/lookups";
import { Instant } from "@/components/attendance/tenant-time-zone";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { AttendancePermissions, IdentityPermissions } from "@/permissions";
import { type McpKeyAction, McpKeyActionDialog } from "../profile/-mcp-key-action-dialog";
import { canDelete, canRevoke } from "../profile/-mcp-keys";
import { McpKeyStatusBadge } from "../profile/-mcp-keys-card";
import { MaxPerUserCard } from "./-max-per-user-card";

export const Route = createFileRoute("/_layout/_authed/identity/mcp-keys")({
  beforeLoad: requirePermission(AttendancePermissions.McpKeys.ManageAll),
  component: McpKeysAdminPage,
});

function useMcpKeyList(
  params: ListParams,
  options?: { query?: { placeholderData?: typeof keepPreviousData } },
) {
  const query = useGetApiAttendanceMcpKeys(
    {
      UserId: params.UserId ? String(params.UserId) : undefined,
      SkipCount: params.SkipCount,
      MaxResultCount: params.MaxResultCount,
    },
    { query: { placeholderData: options?.query?.placeholderData } },
  );
  return {
    ...query,
    data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
  };
}

const mcpKeyService = createCrudService({
  useList: useMcpKeyList,
  listKey: getGetApiAttendanceMcpKeysQueryKey,
  policy: AttendancePermissions.McpKeys.ManageAll,
  supportsFilter: false,
});

const col = createAbpColumns<McpKey>();

/** 端点只按创建时间倒序分页，不认列排序，全部关掉。 */
const columns: TableColumnDef<McpKey>[] = [
  col.display({
    id: "owner",
    header: columnHeader("App::McpKeyOwner"),
    cell: ({ row }) => <span>{row.original.ownerName ?? row.original.userId}</span>,
  }),
  col.text("name", "App::McpKeyName", { enableSorting: false }),
  col.display({
    id: "prefix",
    header: columnHeader("App::McpKeyPrefix"),
    cell: ({ row }) => <span className="font-mono text-xs">{row.original.prefix}…</span>,
  }),
  col.display({
    id: "status",
    header: columnHeader("App::McpKeyStatus"),
    cell: ({ row }) => <McpKeyStatusBadge status={row.original.status} />,
  }),
  col.display({
    id: "created",
    header: columnHeader("App::McpKeyCreated"),
    cell: ({ row }) => <Instant value={row.original.creationTime} />,
  }),
  col.display({
    id: "lastUsed",
    header: columnHeader("App::McpKeyLastUsed"),
    cell: ({ row }) => <LastUsedCell value={row.original.lastUsedAt} />,
  }),
];

function LastUsedCell(props: { value: string | null | undefined }) {
  const L = useLocalization();
  return props.value ? (
    <Instant value={props.value} />
  ) : (
    <span className="text-muted-foreground">{L("App::McpKeyNeverUsed")}</span>
  );
}

function McpKeysAdminPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const canPickUser = can(IdentityPermissions.Users.Default);
  const queryClient = useQueryClient();
  const [action, setAction] = useState<McpKeyAction | null>(null);

  const rowMenu = useCallback(
    (record: McpKey) =>
      canRevoke(record) || canDelete(record) ? (
        <>
          {canRevoke(record) ? (
            <DropdownMenuItem
              variant="destructive"
              onSelect={(event) => {
                event.preventDefault();
                setAction({ kind: "revoke", key: record });
              }}
            >
              <Ban width={14} height={14} />
              {L("App::McpKeyRevoke")}
            </DropdownMenuItem>
          ) : null}
          {canDelete(record) ? (
            <DropdownMenuItem
              variant="destructive"
              onSelect={(event) => {
                event.preventDefault();
                setAction({ kind: "delete", key: record });
              }}
            >
              <Trash2 width={14} height={14} />
              {L("App::McpKeyDelete")}
            </DropdownMenuItem>
          ) : null}
        </>
      ) : null,
    [L],
  );

  const t = useAbpTable(mcpKeyService, {
    columns,
    row: { delete: false, menu: rowMenu },
    query: { defaults: { UserId: "" } },
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::McpKeysAdmin")}</h1>
      <MaxPerUserCard />
      <t.Table empty={L("App::McpKeyEmpty")}>
        {canPickUser ? (
          <t.QueryForm>
            <t.queryForm.AppField name="UserId">
              {(field) => (
                <field.ComboboxField
                  label={L("App::McpKeyOwner")}
                  loadOptions={loadUserOptions}
                  placeholder={L("App::All")}
                />
              )}
            </t.queryForm.AppField>
          </t.QueryForm>
        ) : null}
      </t.Table>
      <McpKeyActionDialog
        action={action}
        onClose={() => setAction(null)}
        onDone={() => queryClient.invalidateQueries({ queryKey: getGetApiAttendanceMcpKeysQueryKey() })}
      />
    </section>
  );
}
