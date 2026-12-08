import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { JcStackAttendanceMcpKeysCreatedMcpKeyDto as CreatedMcpKey } from "@/api/models";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { CopyBlock, McpKeyConfigBlocks } from "./-mcp-key-config";

/** 明文只此一次：不响应遮罩点击与 Esc，也没有右上角关闭，只能点按钮关闭。 */
export function McpKeySecretDialog(props: { created: CreatedMcpKey | null; onClose: () => void }) {
  const L = useLocalization();
  const key = props.created?.plainKey ?? "";
  return (
    <Dialog open={props.created != null}>
      <DialogContent
        className="sm:max-w-2xl"
        showCloseButton={false}
        onEscapeKeyDown={(event) => event.preventDefault()}
        onPointerDownOutside={(event) => event.preventDefault()}
        onInteractOutside={(event) => event.preventDefault()}
      >
        <DialogHeader>
          <DialogTitle>{L("App::McpKeySecretTitle")}</DialogTitle>
        </DialogHeader>
        <Alert>
          <AlertDescription>{L("App::McpKeySecretWarning")}</AlertDescription>
        </Alert>
        <div className="space-y-4">
          <CopyBlock label={L("App::McpKeyPrefix")} value={key} />
          <McpKeyConfigBlocks plainKey={key} />
        </div>
        <DialogFooter>
          <Button type="button" onClick={props.onClose}>
            {L("App::McpKeySecretDone")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
