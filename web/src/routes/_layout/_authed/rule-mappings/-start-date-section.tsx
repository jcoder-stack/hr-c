import { useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { useId, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceRuleMappingsSettingsQueryKey,
  useGetApiAttendanceRuleMappingsSettings,
  usePutApiAttendanceRuleMappingsSettings,
} from "@/api/endpoints/rule-group-mapping/rule-group-mapping";
import type { JcStackAttendancePolicySkippedPeriodDto as SkippedPeriodDto } from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import {
  formatIso,
  ISO_DATE,
  parseIso,
} from "@/components/date-picker/date-io";
import { DatePicker } from "@/components/date-picker/date-picker";
import { Button } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
import { AttendancePermissions } from "@/permissions";

/** 企微规则从哪天起决定考勤组；之前的日子只按花名册等其他来源。保存后后端重建全员分配。 */
export function StartDateSection(props: {
  onSaved: (skipped: SkippedPeriodDto[] | null | undefined) => void;
}) {
  const L = useLocalization();
  const id = useId();
  const queryClient = useQueryClient();
  const showBackendError = useBackendErrorToast();
  const canEdit = usePermission(AttendancePermissions.RuleMappings.Update);
  const settings = useGetApiAttendanceRuleMappingsSettings();
  const saved = settings.data?.weComRuleFrom ?? "";
  // 未改动时跟随服务端的值；改过才用本地草稿
  const [draft, setDraft] = useState<string | null>(null);
  const value = draft ?? saved;

  const save = usePutApiAttendanceRuleMappingsSettings({
    mutation: {
      onSuccess: (result) => {
        toast.success(L("App::RuleMappingStartSaved"));
        setDraft(null);
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceRuleMappingsSettingsQueryKey(),
        });
        props.onSaved(result.items);
      },
      onError: showBackendError,
    },
  });

  if (settings.isPending) return null;
  return (
    <Card>
      <CardHeader>
        <CardTitle>{L("App::RuleMappingStartTitle")}</CardTitle>
        <CardDescription>{L("App::RuleMappingStartHint")}</CardDescription>
      </CardHeader>
      <CardContent className="flex flex-wrap items-center gap-3">
        <div className="w-56">
          <DatePicker
            id={id}
            value={parseIso(value, ISO_DATE)}
            onChange={(date) => setDraft(formatIso(date, ISO_DATE) ?? "")}
            placeholder={L("App::RuleMappingStartNone")}
            disabled={!canEdit || save.isPending}
          />
        </div>
        {canEdit && value !== "" && (
          <Button
            type="button"
            variant="ghost"
            size="sm"
            disabled={save.isPending}
            onClick={() => setDraft("")}
          >
            {L("App::RuleMappingStartClear")}
          </Button>
        )}
        {canEdit && (
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={value === saved || save.isPending}
            onClick={() =>
              save.mutate({
                data: { weComRuleFrom: value === "" ? null : value },
              })
            }
          >
            {L("App::Save")}
          </Button>
        )}
      </CardContent>
    </Card>
  );
}
