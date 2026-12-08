import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { useCallback, useMemo, useState } from "react";
import {
  getGetApiAttendancePeriodsCodeFrontlineReconcileQueryKey,
  useGetApiAttendancePeriodsCodeFrontlineReconcile,
} from "@/api/endpoints/frontline-reconcile/frontline-reconcile";
import { useGetApiAttendancePeriodsCodeFrontlineWorkbench } from "@/api/endpoints/frontline-workbench/frontline-workbench";
import type {
  JcStackAttendanceSettlementFrontlineCompareItems as CompareItems,
  JcStackAttendanceSettlementFrontlineReconcileResultDto as Result,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { AttendancePermissions } from "@/permissions";
import { EmployeeDaySheet } from "@/routes/_layout/_authed/periods/$code/-employee-period-view";
import { type DayTarget, FrontlineDaySheet } from "@/routes/_layout/_authed/periods/$code/frontline/-day-sheet";
import { FrontlinePersonPanel, personSubtitle } from "@/routes/_layout/_authed/periods/$code/frontline/-person-view";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";
import { refreshFrontline } from "@/routes/_layout/_authed/periods/$code/frontline/-refresh";
import { readCompareItems } from "@/routes/_layout/_authed/reconcile/-frontline";

export const Route = createFileRoute("/_layout/_authed/periods/$code/frontline/$employeeId")({
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: FrontlinePersonPage,
});

/** 个人核对的独立页面：工作台里是抽屉弹出，这里留给直接打开的链接。 */
function FrontlinePersonPage() {
  const L = useLocalization();
  const { code, employeeId } = Route.useParams();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [compareItems] = useState(() => readCompareItems());
  const params = useMemo(() => ({ compareItems: compareItems as CompareItems }), [compareItems]);
  const workbench = useGetApiAttendancePeriodsCodeFrontlineWorkbench(code, params);
  const frontline = useGetApiAttendancePeriodsCodeFrontlineReconcile(code, params);
  const result = (frontline.data?.files ?? []).length > 0 ? frontline.data : null;
  const list = workbench.data?.people ?? [];
  const me = list.find((p) => p.employeeId === employeeId);

  const setResult = useCallback(
    (r: Result) => {
      queryClient.setQueryData(getGetApiAttendancePeriodsCodeFrontlineReconcileQueryKey(code, params), r);
      void workbench.refetch();
    },
    [queryClient, code, params, workbench.refetch],
  );
  const [day, setDay] = useState<DayTarget | null>(null);
  const [correcting, setCorrecting] = useState<DayTarget | null>(null);

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="space-y-1">
          <h1 className="text-2xl font-normal">{me?.name ?? (workbench.isPending ? "…" : employeeId)}</h1>
          <p className="text-sm text-muted-foreground">{personSubtitle(L, code, me)}</p>
        </div>
        <Link to="/periods/$code/frontline" params={{ code }} className="whitespace-nowrap text-sm text-muted-foreground underline-offset-4 hover:underline">
          {L("App::FrontlineWorkbench:BackToWorkbench")}
        </Link>
      </div>

      {(workbench.isError && !workbench.data) || (frontline.isError && !frontline.data) ? (
        <LoadFailed
          text={L("App::Frontline:PersonLoadFailed")}
          busy={workbench.isFetching || frontline.isFetching}
          onRetry={() => {
            void workbench.refetch();
            void frontline.refetch();
          }}
        />
      ) : null}

      <FrontlinePersonPanel
        code={code}
        employeeId={employeeId}
        people={list}
        result={result}
        onPerson={(id) => void navigate({ to: "/periods/$code/frontline/$employeeId", params: { code, employeeId: id } })}
        onOpenDay={setDay}
      />

      <FrontlineDaySheet
        code={code}
        target={day}
        result={result}
        onResultChange={setResult}
        onNavigate={setDay}
        onCorrect={(target) => {
          setDay(null);
          setCorrecting(target);
        }}
        onClose={() => setDay(null)}
      />
      <EmployeeDaySheet
        code={code}
        target={correcting}
        onClose={() => {
          setCorrecting(null);
          void refreshFrontline(queryClient, code);
        }}
      />
    </section>
  );
}
