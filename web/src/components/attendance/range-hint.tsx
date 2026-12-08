import { useLocalization } from "@jcoder-stack/abp-react/react";

/**
 * 列表标题下的「当前查询区间」一行。
 *
 * 取 `unknown` 而不是 `string`：值来自 `useAbpTable` 的 `getListParams()`，
 * 它的声明类型只列 ABP 分页协议字段，查询表单自有的 From/To 只能经 `Record<string, unknown>` 读出来。
 *
 * `isDefault` 为假时只显示日期：「默认本月」这句是给没动过筛选的人解释数据从哪来的，
 * 用户自己改过区间后再说一遍反而像在暗示筛选没生效。
 */
export function RangeHint(props: { from: unknown; to: unknown; isDefault: boolean }) {
  const L = useLocalization();
  if (typeof props.from !== "string" || typeof props.to !== "string") return null;
  if (!props.from || !props.to) return null;

  return (
    <p className="text-sm text-muted-foreground tabular-nums">
      {props.isDefault ? `${props.from} – ${props.to} · ` : `${props.from} – ${props.to}`}
      {props.isDefault ? L("App::ListRangeHint") : null}
    </p>
  );
}
