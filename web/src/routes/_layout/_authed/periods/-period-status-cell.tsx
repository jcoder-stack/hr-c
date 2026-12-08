import { useLocalization } from "@jcoder-stack/abp-react/react";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  PERIOD_STATUS_KEYS,
  PERIOD_STATUS_TONE,
} from "@/routes/_layout/_authed/periods/-periods";

/** 周期状态徽章，列表页与首页共用一份码表映射。 */
export function PeriodStatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  const { status } = props;
  if (status === undefined) return null;
  const key = PERIOD_STATUS_KEYS[status];
  return (
    <StatusBadge status={PERIOD_STATUS_TONE[status] ?? "neutral"}>
      {key ? L(key) : status}
    </StatusBadge>
  );
}
