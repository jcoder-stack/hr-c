import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { EyeOff, Link2, Loader2 } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceWecomAccountsQueryKey,
  useGetApiAttendanceWecomAccounts,
  usePostApiAttendanceWecomAccountsAccountIgnore,
} from "@/api/endpoints/we-com-account/we-com-account";
import type {
  GetApiAttendanceWecomAccountsParams,
  JcStackAttendanceDirectoryUnboundAccountBatchDto as BatchDto,
  JcStackAttendanceDirectoryUnboundAccountDto as UnboundAccountDto,
} from "@/api/models";
import { JcStackAttendanceDirectoryUnboundAccountStatus } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { formatPeriod } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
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
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { AttendancePermissions } from "@/permissions";
import { IMPORT_KIND_KEYS } from "@/routes/_layout/_authed/imports/-imports";
import { BindDialog } from "@/routes/_layout/_authed/wecom-accounts/-bind-dialog";
import {
  availableActions,
  UNBOUND_REASON_KEYS,
  UNBOUND_STATUS_KEYS,
  UNBOUND_STATUS_TONE,
} from "@/routes/_layout/_authed/wecom-accounts/-wecom-accounts";

export const Route = createFileRoute("/_layout/_authed/wecom-accounts/")({
  beforeLoad: requirePermission(AttendancePermissions.Employees.Default),
  component: WecomAccountsPage,
});

/** DTO 没有 `id`，账号本身就是主键；拿它当行 id，列表刷新后行按账号对应而不是按下标。 */
type AccountRow = UnboundAccountDto & { id?: string };

const STATUS_VALUES = Object.values(JcStackAttendanceDirectoryUnboundAccountStatus);

/** 单元格里最多列出的批次数；一个账号常跨好几个月的打卡导入，全列出来会把行撑得很高。 */
const MAX_BATCH_LINKS = 3;

/** 状态用三态字符串：`pruneEmpty` 只剔 `""`，「全部」就是不传 Status。 */
function toAccountParams(params: ListParams): GetApiAttendanceWecomAccountsParams {
  return {
    Filter: params.Filter,
    Status: STATUS_VALUES.find((value) => String(value) === params.Status),
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

function useAccountList(
  params: ListParams,
  options?: { query?: { placeholderData?: typeof keepPreviousData } },
) {
  const query = useGetApiAttendanceWecomAccounts(toAccountParams(params), {
    query: { placeholderData: options?.query?.placeholderData },
  });
  const items = useMemo(
    () =>
      (query.data?.items ?? []).map((item): AccountRow => ({ ...item, id: item.account ?? undefined })),
    [query.data],
  );
  return {
    ...query,
    data: { items, totalCount: query.data?.totalCount ?? 0 },
  };
}

const accountService = createCrudService({
  useList: useAccountList,
  listKey: getGetApiAttendanceWecomAccountsQueryKey,
  policy: AttendancePermissions.Employees.Default,
  supportsFilter: true,
});

function ReasonCell(props: { reason: number | undefined }) {
  const L = useLocalization();
  if (props.reason === undefined) return null;
  const key = UNBOUND_REASON_KEYS[props.reason];
  return <span>{key ? L(key) : props.reason}</span>;
}

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return null;
  const key = UNBOUND_STATUS_KEYS[props.status];
  return (
    <StatusBadge status={UNBOUND_STATUS_TONE[props.status] ?? "neutral"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

/** 同一账号在不同导出里可能写成不同的名字，这是判断归属的主要线索，截断时靠 title 补全文。 */
function SeenNamesCell(props: { names: string[] | null | undefined }) {
  const L = useLocalization();
  const text = (props.names ?? []).join(L("App::ListSeparator"));
  return (
    <span className="block max-w-48 truncate" title={text || undefined}>
      {text || "—"}
    </span>
  );
}

function BatchesCell(props: { batches: BatchDto[] | null | undefined }) {
  const L = useLocalization();
  const batches = (props.batches ?? []).filter((batch) => batch.batchId);
  if (batches.length === 0) return <span>—</span>;
  const shown = batches.slice(0, MAX_BATCH_LINKS);
  const rest = batches.length - shown.length;
  return (
    <div className="flex flex-col gap-0.5">
      {shown.map((batch) => {
        const kindKey = batch.kind === undefined ? undefined : IMPORT_KIND_KEYS[batch.kind];
        const label = [
          kindKey ? L(kindKey) : String(batch.kind ?? ""),
          batch.fileName ?? "",
          String(batch.rowCount ?? 0),
        ].join(" · ");
        return (
          <Link
            key={batch.batchId}
            to="/imports/$id"
            params={{ id: batch.batchId ?? "" }}
            className="block max-w-72 truncate underline-offset-4 hover:underline"
            title={label}
          >
            {label}
          </Link>
        );
      })}
      {rest > 0 ? (
        <span className="text-muted-foreground">{L("App::WecomAccountMoreBatches", rest)}</span>
      ) : null}
    </div>
  );
}

const col = createAbpColumns<AccountRow>();

/** 端点没有 `Sorting`，每列都关掉排序，不给 HR 一个点了不动的箭头。 */
const columns: TableColumnDef<AccountRow>[] = [
  col.text("account", "App::WeComAccount", { enableSorting: false }),
  col.display({
    id: "seenNames",
    header: columnHeader("App::WecomAccountSeenNames"),
    cell: ({ row }) => <SeenNamesCell names={row.original.seenNames} />,
  }),
  col.display({
    id: "reason",
    header: columnHeader("App::WecomAccountReason"),
    cell: ({ row }) => <ReasonCell reason={row.original.reason} />,
  }),
  col.display({
    id: "status",
    header: columnHeader("App::WecomAccountStatus"),
    cell: ({ row }) => <StatusCell status={row.original.status} />,
  }),
  col.display({
    id: "seenRange",
    header: columnHeader("App::WecomAccountSeenRange"),
    cell: ({ row }) => (
      <span className="whitespace-nowrap tabular-nums">
        {formatPeriod(row.original.firstSeen, row.original.lastSeen, "—")}
      </span>
    ),
  }),
  col.display({
    id: "pendingRowCount",
    header: columnHeader("App::WecomAccountPendingRows"),
    meta: { align: "right" },
    cell: ({ row }) => <span className="tabular-nums">{row.original.pendingRowCount ?? 0}</span>,
  }),
  col.display({
    id: "batches",
    header: columnHeader("App::WecomAccountBatches"),
    cell: ({ row }) => <BatchesCell batches={row.original.batches} />,
  }),
  col.display({
    id: "boundEmployee",
    header: columnHeader("App::WecomAccountBoundEmployee"),
    cell: ({ row }) => <span>{row.original.boundEmployeeName ?? "—"}</span>,
  }),
];

function WecomAccountsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const [binding, setBinding] = useState<AccountRow | null>(null);
  const [ignoring, setIgnoring] = useState<AccountRow | null>(null);
  const [confirming, setConfirming] = useState(false);

  const canBind = can(AttendancePermissions.Employees.BindAccount);
  const ignoreAsync = usePostApiAttendanceWecomAccountsAccountIgnore().mutateAsync;

  const rowMenu = useCallback(
    (record: AccountRow) => {
      const actions = availableActions(record.status, canBind);
      if (!actions.bind && !actions.ignore) return null;
      return (
        <>
          {actions.bind ? (
            <DropdownMenuItem
              onSelect={(event) => {
                event.preventDefault();
                setBinding(record);
              }}
            >
              <Link2 width={14} height={14} />
              {L("App::WecomAccountBind")}
            </DropdownMenuItem>
          ) : null}
          {actions.ignore ? (
            <DropdownMenuItem
              variant="destructive"
              onSelect={(event) => {
                event.preventDefault();
                setIgnoring(record);
              }}
            >
              <EyeOff width={14} height={14} />
              {L("App::WecomAccountIgnore")}
            </DropdownMenuItem>
          ) : null}
        </>
      );
    },
    [canBind, L],
  );

  const t = useAbpTable(accountService, {
    columns,
    row: { delete: false, menu: rowMenu },
    query: { defaults: { Status: String(JcStackAttendanceDirectoryUnboundAccountStatus.NUMBER_0) } },
  });

  const confirmIgnore = async () => {
    if (!ignoring) return;
    setConfirming(true);
    try {
      await ignoreAsync({ account: ignoring.account ?? "" });
      toast.success(L("App::WecomAccountIgnored"));
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceWecomAccountsQueryKey() });
      setIgnoring(null);
    } catch (error) {
      showError(error);
    } finally {
      setConfirming(false);
    }
  };

  return (
    <section className="space-y-4">
      <div>
        <h1 className="text-2xl font-normal">{L("App::WecomAccounts")}</h1>
        <p className="text-sm text-muted-foreground">{L("App::WecomAccountsDesc")}</p>
      </div>

      <t.Table empty={L("App::WecomAccountEmpty")} searchPlaceholder={L("App::WecomAccountsSearch")}>
        <t.QueryForm>
          <t.queryForm.AppField name="Status">
            {(field) => (
              <field.SelectField
                label={L("App::WecomAccountStatus")}
                options={[
                  { value: "", label: L("App::All") },
                  ...STATUS_VALUES.map((value) => ({
                    value: String(value),
                    label: L(UNBOUND_STATUS_KEYS[value]),
                  })),
                ]}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>

      {binding ? (
        <BindDialog
          account={binding.account ?? ""}
          seenNames={binding.seenNames ?? []}
          open
          onOpenChange={(open) => (open ? undefined : setBinding(null))}
        />
      ) : null}

      <AlertDialog
        open={ignoring !== null}
        onOpenChange={(open) => {
          if (!open && !confirming) setIgnoring(null);
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::WecomAccountIgnoreTitle", ignoring?.account ?? "")}</AlertDialogTitle>
            <AlertDialogDescription>
              {L(
                "App::WecomAccountIgnoreConfirm",
                ignoring?.account ?? "",
                ignoring?.pendingRowCount ?? 0,
              )}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={confirming}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={confirming}
              onClick={(event) => {
                // AlertDialogAction 是 Radix Close：不阻止默认行为，本层会在请求发出前就关掉
                event.preventDefault();
                void confirmIgnore();
              }}
            >
              {confirming ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("App::WecomAccountIgnore")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
