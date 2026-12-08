import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useEffect, useState } from "react";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { HOLIDAY_ENTRY_TYPE_KEYS } from "@/routes/_layout/_authed/holiday-calendars/-calendar";

export type PrefillItem = { date: string; type: number; description: string };

/**
 * 预填的确认弹窗。它不只是一道防线，更是**记录意图的入口**：
 * 取消掉的日期会被记成排除，下次预填不再问同一天。
 *
 * 之前没有这一步，预填直接补完只报个数字——于是「2026-06-20 业务上定为上班日」
 * 这种拍过板的决定，会被当成缺失补回去，而提示语说的是「补入 1 条，已有的未改动」。
 */
export function PrefillDialog(props: {
  plan: PrefillItem[] | null;
  year: number;
  onConfirm: (accepted: ReadonlySet<string>) => void;
  onCancel: () => void;
}) {
  const L = useLocalization();
  const { plan } = props;
  const [accepted, setAccepted] = useState<ReadonlySet<string>>(new Set());

  // 每次重新算出计划都默认全选：取消是表态，不该被上一次的选择带着走
  useEffect(() => {
    setAccepted(new Set((plan ?? []).map((item) => item.date)));
  }, [plan]);

  const toggle = (date: string) => {
    setAccepted((current) => {
      const next = new Set(current);
      if (!next.delete(date)) next.add(date);
      return next;
    });
  };

  return (
    <Dialog open={plan !== null} onOpenChange={(open) => !open && props.onCancel()}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L("App::HolidayCalendar:PrefillConfirmTitle")}</DialogTitle>
          <DialogDescription>
            {L("App::HolidayCalendar:PrefillConfirmHint", String(props.year))}
          </DialogDescription>
        </DialogHeader>

        <ul className="max-h-80 divide-y overflow-y-auto rounded-lg border">
          {(plan ?? []).map((item) => (
            <li key={item.date} className="flex items-center gap-3 px-3 py-2 text-sm">
              <Checkbox
                id={`prefill-${item.date}`}
                checked={accepted.has(item.date)}
                onCheckedChange={() => toggle(item.date)}
              />
              <Label htmlFor={`prefill-${item.date}`} className="flex-1 font-normal">
                <span className="tabular-nums">{item.date}</span>
                <span className="ml-3 text-muted-foreground">
                  {L(HOLIDAY_ENTRY_TYPE_KEYS[item.type])}
                  {item.description ? ` · ${item.description}` : ""}
                </span>
              </Label>
            </li>
          ))}
        </ul>

        <DialogFooter>
          <Button type="button" variant="outline" onClick={props.onCancel}>
            {L("Form:Cancel")}
          </Button>
          <Button type="button" onClick={() => props.onConfirm(accepted)}>
            {L("App::HolidayCalendar:PrefillConfirm", String(accepted.size))}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
