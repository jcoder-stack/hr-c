import { useLocalization } from "@jcoder-stack/abp-react/react";
import { RefreshCw } from "lucide-react";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";

/** 对账结果来自哪次上传：打开页面时拿保存的表内容与系统现在的数字现比，纠正、重算后点刷新即可，不必重传。 */
export function SavedLine(props: {
  savedAtUtc?: string | null;
  savedBy?: string | null;
  files?: string | null;
  refreshing: boolean;
  onRefresh: () => void;
}) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  return (
    <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border bg-card px-4 py-3 text-sm">
      <p className="text-muted-foreground">
        {L("App::Reconcile:Saved", formatInstant(props.savedAtUtc, timeZone), props.savedBy ?? "—", props.files ?? "")}
      </p>
      <Button variant="outline" size="sm" disabled={props.refreshing} onClick={props.onRefresh}>
        <RefreshCw width={14} height={14} />
        {L("App::Reconcile:Refresh")}
      </Button>
    </div>
  );
}
