import type { ReactNode } from "react";

/**
 * 卡片里的一行规则：左边是规则名与「留空意味着什么」，右边并排两格控件。窄屏堆叠。
 * 放在 `divide-y` 的出血容器里用，行与行之间的分隔线由容器给。
 */
export function RuleRow(props: { label: string; hint?: string; children: ReactNode }) {
  return (
    <div className="grid items-start gap-3 px-4 py-3 sm:grid-cols-[128px_repeat(2,minmax(0,1fr))]">
      <div className="sm:pt-6">
        <span className="block text-sm font-medium">{props.label}</span>
        {props.hint && <span className="block text-xs text-muted-foreground">{props.hint}</span>}
      </div>
      {props.children}
    </div>
  );
}
