import { useLocalization } from "@jcoder-stack/abp-react/react";
import { CopyButton } from "@/components/copy-button";
import { claudeCommand, clientConfigJson, mcpUrl } from "./-mcp-keys";

/** 客户端配置两块（mcpServers JSON 与 claude mcp add 命令），地址取当前站点；新建结果框传真密钥，教程传占位符。 */
export function McpKeyConfigBlocks(props: { plainKey: string }) {
  const L = useLocalization();
  const url = typeof window === "undefined" ? "" : mcpUrl(window.location.origin);
  return (
    <>
      <CopyBlock label={L("App::McpKeySecretConfigJson")} value={clientConfigJson(url, props.plainKey)} multiline />
      <CopyBlock label={L("App::McpKeySecretClaude")} value={claudeCommand(url, props.plainKey)} />
    </>
  );
}

export function CopyBlock(props: { label: string; value: string; multiline?: boolean }) {
  return (
    <div className="space-y-1.5">
      <div className="flex items-center justify-between gap-2">
        <span className="text-sm text-muted-foreground">{props.label}</span>
        <CopyButton value={props.value} />
      </div>
      <pre
        className={`overflow-x-auto rounded-md bg-muted px-3 py-2 font-mono text-xs ${props.multiline ? "whitespace-pre" : "whitespace-pre-wrap break-all"}`}
      >
        {props.value}
      </pre>
    </div>
  );
}
