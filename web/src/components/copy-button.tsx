import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Check, Copy } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { Button } from "@/components/ui/button";

/** 复制到剪贴板。navigator.clipboard 只在安全上下文可用：站点走 https，本地 localhost 也算。 */
export function CopyButton(props: { value: string; label?: string }) {
  const L = useLocalization();
  const [copied, setCopied] = useState(false);
  return (
    <Button
      type="button"
      variant="outline"
      size="sm"
      onClick={async () => {
        await navigator.clipboard.writeText(props.value);
        setCopied(true);
        toast.success(L("App::Copied"));
        setTimeout(() => setCopied(false), 2000);
      }}
    >
      {copied ? <Check width={14} height={14} /> : <Copy width={14} height={14} />}
      {props.label ?? L("App::Copy")}
    </Button>
  );
}
