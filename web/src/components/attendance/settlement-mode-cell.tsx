import { useLocalization } from "@jcoder-stack/abp-react/react";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { isManualSettlement, isPresumedPresent, SETTLEMENT_MODE, SETTLEMENT_MODE_KEYS } from "@/components/attendance/settlement-mode";

/** 只给非系统核算标徽标；系统核算是常态，逐行写「系统」是噪音。 */
export function SettlementModeCell(props: { value: number | undefined }) {
  const L = useLocalization();
  if (isManualSettlement(props.value))
    return <StatusBadge status="warning">{L(SETTLEMENT_MODE_KEYS[SETTLEMENT_MODE.Manual])}</StatusBadge>;
  if (isPresumedPresent(props.value))
    return <StatusBadge status="info">{L(SETTLEMENT_MODE_KEYS[SETTLEMENT_MODE.PresumedPresent])}</StatusBadge>;
  return <span className="text-muted-foreground">—</span>;
}
