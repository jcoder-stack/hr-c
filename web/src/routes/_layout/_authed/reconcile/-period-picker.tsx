import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useMemo } from "react";
import { useGetApiAttendancePeriods } from "@/api/endpoints/period/period";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { sortPeriodsByDateFromDesc } from "@/routes/_layout/_authed/periods/-periods";

/** 对账页先选周期：只列汇总过的周期，系统一侧的数字取自周期汇总。 */
export function PeriodPicker(props: { value: string | undefined; onChange: (code: string) => void }) {
  const L = useLocalization();
  const query = useGetApiAttendancePeriods({}, { query: {} });
  const periods = useMemo(
    () => sortPeriodsByDateFromDesc(query.data?.items ?? []).filter((p) => p.code && p.summarizedAtUtc),
    [query.data],
  );
  return (
    <Select value={props.value ?? ""} onValueChange={props.onChange}>
      <SelectTrigger className="w-40" aria-label={L("App::Reconcile:Period")}>
        <SelectValue placeholder={L("App::Reconcile:PickPeriod")} />
      </SelectTrigger>
      <SelectContent>
        {periods.map((p) => (
          <SelectItem key={p.code} value={p.code ?? ""}>
            {p.code}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}
