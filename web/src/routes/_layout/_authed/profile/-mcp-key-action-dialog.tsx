import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { useDeleteApiAttendanceMcpKeysId, usePostApiAttendanceMcpKeysIdRevoke } from "@/api/endpoints/mcp-key/mcp-key";
import type { JcStackAttendanceMcpKeysMcpKeyDto as McpKey } from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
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

export type McpKeyAction = { kind: "revoke" | "delete"; key: McpKey };

const TEXT = {
  revoke: {
    title: "App::McpKeyRevokeTitle",
    description: "App::McpKeyRevokeDescription",
    confirm: "App::McpKeyRevoke",
    done: "App::McpKeyRevoked",
  },
  delete: {
    title: "App::McpKeyDeleteTitle",
    description: "App::McpKeyDeleteDescription",
    confirm: "App::McpKeyDelete",
    done: "App::McpKeyDeleted",
  },
} as const;

/** 撤销与删除共用的确认框；请求成功后才关闭并回调 onDone（调用方刷新列表）。 */
export function McpKeyActionDialog(props: {
  action: McpKeyAction | null;
  onClose: () => void;
  onDone: () => Promise<unknown>;
}) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const [busy, setBusy] = useState(false);
  const revokeAsync = usePostApiAttendanceMcpKeysIdRevoke().mutateAsync;
  const deleteAsync = useDeleteApiAttendanceMcpKeysId().mutateAsync;
  const action = props.action;
  const text = TEXT[action?.kind ?? "revoke"];

  const confirm = async () => {
    if (!action?.key.id) return;
    setBusy(true);
    try {
      const id = action.key.id;
      await (action.kind === "delete" ? deleteAsync({ id }) : revokeAsync({ id }));
      toast.success(L(text.done));
      await props.onDone();
      props.onClose();
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  };

  return (
    <AlertDialog
      open={action != null}
      onOpenChange={(open) => {
        if (!open && !busy) props.onClose();
      }}
    >
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{L(text.title, action?.key.name ?? "")}</AlertDialogTitle>
          <AlertDialogDescription>{L(text.description)}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel disabled={busy}>{L("Form:Cancel")}</AlertDialogCancel>
          <AlertDialogAction
            disabled={busy}
            onClick={(event) => {
              // AlertDialogAction 默认在请求发出前就关掉本层；改由 confirm 成功后关闭
              event.preventDefault();
              void confirm();
            }}
          >
            {busy && <Loader2 className="animate-spin" width={14} height={14} />}
            {L(text.confirm)}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}
