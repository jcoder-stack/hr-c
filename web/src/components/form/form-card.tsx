import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

/** 表单分区卡片：分区标题 + 卡片容器，宽面板里靠它把长表单切成几段。
 *  标题与 `FormSection` 同规格（13px / semibold）：中文没有大小写变换，`uppercase` 是空转，
 *  只剩下「比正文小一号」这一个实际效果。 */
export function FormCard(props: {
  title: string;
  description?: string;
  /** 标题行右侧的控件，如整张卡的总开关。 */
  action?: ReactNode;
  children: ReactNode;
  className?: string;
}) {
  return (
    // div 而非 section：查看态的 SheetForm 把内容放进 <dl>，<dl> 里只允许 div 包裹 dt/dd。
    // data-form-card 给查看态的 SheetForm 容器识别：里面是分区卡片时它就不再自己当外框卡片。
    <div data-form-card="" className={cn("space-y-4 rounded-lg border bg-card p-4", props.className)}>
      <div className="flex items-start justify-between gap-4">
        <div className="space-y-1">
          <h3 className="text-sm font-semibold">{props.title}</h3>
          {props.description !== undefined && (
            <p className="text-xs text-muted-foreground">{props.description}</p>
          )}
        </div>
        {props.action}
      </div>
      {props.children}
    </div>
  );
}
