import { useLocalization } from "@jcoder-stack/abp-react/react";
import { dayOfWeek } from "@/components/attendance/time";
import { WEEKDAY_KEYS } from "@/routes/_layout/_authed/periods/$code/-day-cells";

export interface PreviewDayRow {
  date: string | undefined;
  /** 右侧文字，已本地化。 */
  label: string;
  /** 判定之后的附注（如确认人与日期），已本地化；不传则不显示。 */
  note?: string;
}

function DateCell(props: { date: string | undefined }) {
  const L = useLocalization();
  const date = props.date ?? "";
  return (
    <span className="whitespace-nowrap tabular-nums">
      {date}
      {date ? <span className="ml-2 text-muted-foreground">{L(WEEKDAY_KEYS[dayOfWeek(date)])}</span> : null}
    </span>
  );
}

/**
 * 批量操作干跑的结果：会处理的日子（带判定）与被跳过的日子（带原因）。
 * 「确认无误」与「撤销本周期全部确认」共用，两边只有词条不同。
 */
export function DayPreviewList(props: {
  rows: PreviewDayRow[];
  skipped: PreviewDayRow[];
  countKey: string;
  nothingKey: string;
  skippedTitleKey: string;
}) {
  const L = useLocalization();
  const { rows, skipped } = props;
  return (
    <div className="space-y-2">
      <p className="text-xs text-muted-foreground">
        {rows.length === 0 ? L(props.nothingKey) : L(props.countKey, rows.length)}
      </p>
      {rows.length > 0 ? (
        <ul className="max-h-56 divide-y divide-border overflow-y-auto rounded-md border border-border text-sm">
          {rows.map((row) => (
            <li key={row.date} className="flex items-baseline justify-between gap-4 px-2 py-1.5">
              <DateCell date={row.date} />
              <span className="text-right">
                {row.label}
                {row.note ? <span className="ml-2 text-xs text-muted-foreground">{row.note}</span> : null}
              </span>
            </li>
          ))}
        </ul>
      ) : null}
      {skipped.length > 0 ? (
        <div className="space-y-1">
          <p className="text-xs text-muted-foreground">{L(props.skippedTitleKey, skipped.length)}</p>
          <ul className="max-h-32 divide-y divide-border overflow-y-auto rounded-md border border-border text-sm text-muted-foreground">
            {skipped.map((row) => (
              <li key={row.date} className="flex items-baseline justify-between gap-4 px-2 py-1.5">
                <DateCell date={row.date} />
                <span>{row.label}</span>
              </li>
            ))}
          </ul>
        </div>
      ) : null}
    </div>
  );
}
