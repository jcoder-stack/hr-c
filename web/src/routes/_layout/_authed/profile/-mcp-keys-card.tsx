import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { KeyRound, Plus } from "lucide-react";
import { useState } from "react";
import { getGetApiAttendanceMcpKeysMineQueryKey, useGetApiAttendanceMcpKeysMine } from "@/api/endpoints/mcp-key/mcp-key";
import type { JcStackAttendanceMcpKeysCreatedMcpKeyDto as CreatedMcpKey } from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { type McpKeyAction, McpKeyActionDialog } from "./-mcp-key-action-dialog";
import { McpKeyCreateDialog } from "./-mcp-key-create-dialog";
import { McpKeyGuide } from "./-mcp-key-guide";
import { McpKeySecretDialog } from "./-mcp-key-secret-dialog";
import { canDelete, canRevoke, expiryDisplayDate, MCP_KEY_STATUS, usableCount } from "./-mcp-keys";

export function McpKeyStatusBadge(props: { status?: number }) {
  const L = useLocalization();
  if (props.status === MCP_KEY_STATUS.Usable)
    return <StatusBadge status="success">{L("App::McpKeyStatusUsable")}</StatusBadge>;
  if (props.status === MCP_KEY_STATUS.Expired)
    return <StatusBadge status="warning">{L("App::McpKeyStatusExpired")}</StatusBadge>;
  return <StatusBadge status="neutral">{L("App::McpKeyStatusRevoked")}</StatusBadge>;
}

export function McpKeysCard() {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const queryClient = useQueryClient();
  const query = useGetApiAttendanceMcpKeysMine();
  const [creating, setCreating] = useState(false);
  const [created, setCreated] = useState<CreatedMcpKey | null>(null);
  const [action, setAction] = useState<McpKeyAction | null>(null);

  const items = query.data?.items ?? [];
  const max = query.data?.maxPerUser ?? 0;
  const used = usableCount(items);
  const atLimit = used >= max;
  const refresh = () => queryClient.invalidateQueries({ queryKey: getGetApiAttendanceMcpKeysMineQueryKey() });

  return (
    <Card>
      <CardHeader>
        <div className="flex items-start justify-between gap-4">
          <div className="space-y-1.5">
            <CardTitle className="flex items-center gap-2">
              <KeyRound width={16} height={16} />
              {L("App::McpKeys")}
              <McpKeyGuide />
            </CardTitle>
            <CardDescription>{L("App::McpKeysIntro")}</CardDescription>
          </div>
          {query.data ? (
            <span className="shrink-0 text-sm text-muted-foreground tabular-nums">
              {L("App::McpKeysUsage", String(used), String(max))}
            </span>
          ) : null}
        </div>
      </CardHeader>
      <CardContent className="space-y-4">
        {query.isPending ? (
          <Skeleton className="h-24 w-full" />
        ) : items.length === 0 ? (
          <p className="text-sm text-muted-foreground">{L("App::McpKeyEmpty")}</p>
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{L("App::McpKeyName")}</TableHead>
                <TableHead>{L("App::McpKeyPrefix")}</TableHead>
                <TableHead>{L("App::McpKeyStatus")}</TableHead>
                <TableHead>{L("App::McpKeyExpiresOn")}</TableHead>
                <TableHead>{L("App::McpKeyLastUsed")}</TableHead>
                <TableHead />
              </TableRow>
            </TableHeader>
            <TableBody>
              {items.map((key) => (
                <TableRow key={key.id}>
                  <TableCell>{key.name}</TableCell>
                  <TableCell className="font-mono text-xs">{key.prefix}…</TableCell>
                  <TableCell>
                    <McpKeyStatusBadge status={key.status} />
                  </TableCell>
                  <TableCell className="tabular-nums">
                    {key.expiresAt ? expiryDisplayDate(key.expiresAt, timeZone) : L("App::McpKeyNeverExpires")}
                  </TableCell>
                  <TableCell className="tabular-nums">
                    {key.lastUsedAt ? formatInstant(key.lastUsedAt, timeZone) : L("App::McpKeyNeverUsed")}
                  </TableCell>
                  <TableCell className="text-right">
                    {canRevoke(key) ? (
                      <Button type="button" variant="ghost" size="sm" onClick={() => setAction({ kind: "revoke", key })}>
                        {L("App::McpKeyRevoke")}
                      </Button>
                    ) : null}
                    {canDelete(key) ? (
                      <Button type="button" variant="ghost" size="sm" onClick={() => setAction({ kind: "delete", key })}>
                        {L("App::McpKeyDelete")}
                      </Button>
                    ) : null}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <div className="flex items-center justify-end gap-3">
          {atLimit && query.data ? (
            <span className="text-sm text-muted-foreground">{L("App::McpKeyLimitReached")}</span>
          ) : null}
          <Button type="button" disabled={atLimit || !query.data} onClick={() => setCreating(true)}>
            <Plus width={14} height={14} />
            {L("App::McpKeyNew")}
          </Button>
        </div>
      </CardContent>

      <McpKeyCreateDialog
        open={creating}
        onOpenChange={setCreating}
        onCreated={(result) => {
          setCreating(false);
          setCreated(result);
          void refresh();
        }}
      />
      <McpKeySecretDialog created={created} onClose={() => setCreated(null)} />
      <McpKeyActionDialog action={action} onClose={() => setAction(null)} onDone={refresh} />
    </Card>
  );
}
