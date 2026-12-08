import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Button } from "@/components/ui/button";

/** 数据没取到：说清缺的是什么并给重试，不让空数据被看成「一致」。 */
export function LoadFailed(props: { text: string; busy: boolean; onRetry: () => void }) {
  const L = useLocalization();
  return (
    <div role="alert" className="flex items-center justify-between gap-3 rounded-lg bg-status-error/10 px-3 py-2 text-sm text-status-error">
      <span>{props.text}</span>
      <Button size="sm" variant="outline" className="h-7" disabled={props.busy} onClick={props.onRetry}>
        {L("App::Frontline:Retry")}
      </Button>
    </div>
  );
}
