import { useLocalization } from "@jcoder-stack/abp-react/react";
import { CircleHelp } from "lucide-react";
import { useState } from "react";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { CopyBlock, McpKeyConfigBlocks } from "./-mcp-key-config";
import { rootCertCommands } from "./-mcp-keys";

const STEPS = [
  "App::McpKeyGuideStep1",
  "App::McpKeyGuideStep2",
  "App::McpKeyGuideStep3",
  "App::McpKeyGuideStep4",
  "App::McpKeyGuideStep5",
] as const;

/** 卡片标题旁的「?」：悬停一句话说明，点击打开 WorkBuddy 配置步骤与可复制的配置模板。 */
export function McpKeyGuide() {
  const L = useLocalization();
  const [open, setOpen] = useState(false);
  const placeholder = L("App::McpKeyGuidePlaceholder");
  const certCommands = typeof window === "undefined" ? null : rootCertCommands(window.location.origin);
  return (
    <>
      <Tooltip>
        <TooltipTrigger asChild>
          <Button
            type="button"
            variant="ghost"
            size="icon-xs"
            className="text-muted-foreground"
            aria-label={L("App::McpKeyGuideTitle")}
            onClick={() => setOpen(true)}
          >
            <CircleHelp className="size-4" width={16} height={16} />
          </Button>
        </TooltipTrigger>
        <TooltipContent>{L("App::McpKeyGuideHint")}</TooltipContent>
      </Tooltip>
      <Dialog open={open} onOpenChange={setOpen}>
        <DialogContent className="sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>{L("App::McpKeyGuideTitle")}</DialogTitle>
            <DialogDescription>{L("App::McpKeyGuidePrerequisite")}</DialogDescription>
          </DialogHeader>
          {certCommands && (
            <div className="space-y-4">
              <CopyBlock label={L("App::McpKeyGuideCertMac")} value={certCommands.mac} />
              <CopyBlock label={L("App::McpKeyGuideCertWindows")} value={certCommands.windows} />
            </div>
          )}
          <ol className="list-decimal space-y-2 pl-5 text-sm">
            {STEPS.map((step) => (
              <li key={step}>{L(step, placeholder)}</li>
            ))}
          </ol>
          <Alert>
            <AlertDescription>{L("App::McpKeyGuideReplaceKey", placeholder)}</AlertDescription>
          </Alert>
          <div className="space-y-4">
            <McpKeyConfigBlocks plainKey={placeholder} />
          </div>
          <DialogFooter>
            <Button type="button" onClick={() => setOpen(false)}>
              {L("App::McpKeyGuideClose")}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
}
