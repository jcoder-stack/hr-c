import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { ChevronRight } from "lucide-react";
import { useState } from "react";
import { z } from "zod";
import { useGetApiAttendancePeriodsCodeWecomNoRecords } from "@/api/endpoints/we-com-no-record/we-com-no-record";
import type {
  JcStackAttendanceSettlementWeComNoRecordGroupDto as GroupDto,
  JcStackAttendanceSettlementWeComNoRecordPersonDto as PersonDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Skeleton } from "@/components/ui/skeleton";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { AttendancePermissions } from "@/permissions";
import { BulkMakeupDialog, useCanBulkMakeup } from "@/routes/_layout/_authed/periods/$code/-bulk-makeup-dialog";
import { ConfirmDialog } from "@/routes/_layout/_authed/periods/$code/-confirm-dialog";
import { RevokeConfirmationsDialog } from "@/routes/_layout/_authed/periods/$code/-revoke-confirmations-dialog";
import { NO_RECORD_STATE, spanText, unwrittenText } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

const searchSchema = z.object({
  state: z.enum(["pending", "confirmed"]).optional().catch(undefined),
});

export const Route = createFileRoute("/_layout/_authed/periods/$code/wecom-no-record")({
  validateSearch: searchSchema,
  beforeLoad: requirePermission(AttendancePermissions.Calculation.Default),
  component: WeComNoRecordPage,
});

/** 切换周期只换路由参数，按周期号重挂，免得上一期开着的对话框串到下一期。 */
function WeComNoRecordPage() {
  const { code } = Route.useParams();
  return <WeComNoRecord key={code} code={code} />;
}

function WeComNoRecord({ code }: { code: string }) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const state = Route.useSearch().state ?? "pending";
  const confirmed = state === "confirmed";
  const navigate = useNavigate({ from: Route.fullPath });
  const query = useGetApiAttendancePeriodsCodeWecomNoRecords(code, {
    state: confirmed ? NO_RECORD_STATE.Confirmed : NO_RECORD_STATE.Pending,
  });
  const [acting, setActing] = useState<PersonDto | null>(null);
  const [bulkMakeupOpen, setBulkMakeupOpen] = useState(false);
  const canBulkMakeup = useCanBulkMakeup();
  const canAct = can(confirmed ? AttendancePermissions.Corrections.Revoke : AttendancePermissions.Corrections.Create);
  const groups = query.data?.items ?? [];

  // 日期为空时两个接口都会当成整个周期，宁可不打开
  const dates = acting?.dates ?? [];
  const dialog = acting?.employeeId && dates.length > 0
    ? {
        onOpenChange: (open: boolean) => (open ? undefined : setActing(null)),
        employeeId: acting.employeeId,
        employeeName: acting.employeeName ?? undefined,
        periodCode: code,
        dates,
      }
    : null;

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::WeComNoRecord:Title")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">
            {code} · {L("App::WeComNoRecord:RangeHint")}
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-4">
          {canBulkMakeup ? (
            <Button type="button" variant="outline" onClick={() => setBulkMakeupOpen(true)}>
              {L("App::BulkMakeup:Title")}
            </Button>
          ) : null}
          <Link
            to="/periods/$code"
            params={{ code }}
            className="text-sm text-muted-foreground underline-offset-4 hover:underline"
          >
            {L("App::BackToWorkbench")}
          </Link>
        </div>
      </div>

      <p className="rounded-xl border bg-card p-4 text-sm">{L("App::WeComNoRecord:PageHint")}</p>

      <div className="flex justify-end">
        <ToggleGroup
          type="single"
          variant="outline"
          size="sm"
          aria-label={L("App::WeComNoRecord:State")}
          value={state}
          // Radix 在再次点击当前项时发空串，那不是一个状态，忽略掉
          onValueChange={(value) => {
            if (value !== "pending" && value !== "confirmed") return;
            setActing(null);
            void navigate({ search: { state: value === "confirmed" ? value : undefined }, replace: true });
          }}
        >
          <ToggleGroupItem value="pending">{L("App::WeComNoRecord:Pending")}</ToggleGroupItem>
          <ToggleGroupItem value="confirmed">{L("App::WeComNoRecord:Confirmed")}</ToggleGroupItem>
        </ToggleGroup>
      </div>

      {query.isError ? (
        <FormErrorSummary errors={[L("App::WeComNoRecord:LoadFailed")]} />
      ) : query.isPending ? (
        <Skeleton className="h-40 rounded-xl" />
      ) : groups.length === 0 ? (
        <p className="rounded-xl border bg-card p-4 text-sm text-muted-foreground">
          {L(confirmed ? "App::WeComNoRecord:EmptyConfirmed" : "App::WeComNoRecord:EmptyPending")}
        </p>
      ) : (
        <div className="space-y-3">
          {groups.map((group) => (
            <GroupBlock
              key={[
                state,
                group.attendanceGroupId,
                group.previousRuleId,
                group.previousRuleName,
                group.from,
                group.to,
                group.ongoing,
              ].join("|")}
              code={code}
              group={group}
              confirmed={confirmed}
              canAct={canAct}
              onAct={setActing}
            />
          ))}
        </div>
      )}

      {dialog === null ? null : confirmed ? (
        <RevokeConfirmationsDialog {...dialog} />
      ) : (
        <ConfirmDialog {...dialog} />
      )}
      {bulkMakeupOpen ? (
        <BulkMakeupDialog code={code} lockedToWeComNoRecord onClose={() => setBulkMakeupOpen(false)} />
      ) : null}
    </section>
  );
}

/** 同一考勤组、同一条之前的企微规则、同一段日子的人多半是同一个原因，一块一起看。名单是完整结果集，不分页。 */
function GroupBlock(props: {
  code: string;
  group: GroupDto;
  confirmed: boolean;
  canAct: boolean;
  onAct: (person: PersonDto) => void;
}) {
  const L = useLocalization();
  const { group } = props;
  const people = group.people ?? [];
  const span = spanText(group.from ?? "", group.to ?? "", group.ongoing ?? false, (date) =>
    L("App::WeComNoRecord:Since", date),
  );
  const showAction = props.canAct || props.confirmed;
  return (
    <Collapsible defaultOpen className="rounded-xl border bg-card">
      <CollapsibleTrigger className="group flex w-full items-start gap-2 rounded-xl px-4 py-3 text-left text-sm focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none">
        <ChevronRight
          width={16}
          height={16}
          aria-hidden
          className="mt-0.5 shrink-0 transition-transform group-data-[state=open]:rotate-90"
        />
        <span className="flex min-w-0 flex-wrap items-baseline gap-x-3 gap-y-1">
          <span className="tabular-nums">
            <span className="font-medium">{group.attendanceGroupName || "—"}</span> · {span} ·{" "}
            {L("App::ScheduleAnomaly:People", people.length)}
          </span>
          <span className="text-xs text-muted-foreground">
            {L("App::WeComNoRecord:PreviousRule", group.previousRuleName || "—")}
          </span>
        </span>
      </CollapsibleTrigger>
      <CollapsibleContent className="px-4 pb-3">
        {/* 单元格不出纵向内距，行高由表声明；这张表一格两行字，40px 的常规行高会贴线 */}
        <Table className="[&_td]:h-14">
          <TableHeader>
            <TableRow>
              <TableHead>{L("App::SummaryEmployee")}</TableHead>
              <TableHead>{L("App::WeComNoRecord:Dates")}</TableHead>
              <TableHead>{L("App::WeComNoRecord:Unwritten")}</TableHead>
              {showAction ? <TableHead>{L("App::WeComNoRecord:Action")}</TableHead> : null}
            </TableRow>
          </TableHeader>
          <TableBody>
            {people.map((person) => (
              <PersonRow key={person.employeeId} {...props} person={person} span={span} showAction={showAction} />
            ))}
          </TableBody>
        </Table>
      </CollapsibleContent>
    </Collapsible>
  );
}

function PersonRow(props: {
  code: string;
  person: PersonDto;
  span: string;
  confirmed: boolean;
  canAct: boolean;
  showAction: boolean;
  onAct: (person: PersonDto) => void;
}) {
  const L = useLocalization();
  const { person } = props;
  const punches = (person.unwrittenPunches ?? []).map((punch) => ({
    date: punch.date ?? "",
    timeLocal: punch.timeLocal ?? "",
  }));
  const identity = [person.weComAccount, person.departmentName].filter(Boolean).join(" · ");
  return (
    <TableRow>
      <TableCell className={CELL_TRIGGER_META.className}>
        <span className="font-medium">
          <EmployeePeriodLink
            code={props.code}
            employeeId={person.employeeId ?? ""}
            name={person.employeeName}
            fill
          >
            {person.employeeName}
          </EmployeePeriodLink>
        </span>
        {identity ? (
          <span title={identity} className="block max-w-72 truncate text-xs text-muted-foreground">
            {identity}
          </span>
        ) : null}
      </TableCell>
      <TableCell className="tabular-nums">
        {L("App::WeComNoRecord:DatesValue", props.span, person.dates?.length ?? 0)}
      </TableCell>
      <TableCell className="min-w-40 whitespace-normal tabular-nums">
        {punches.length === 0 ? (
          <span className="text-muted-foreground">{unwrittenText(punches)}</span>
        ) : (
          <>
            {unwrittenText(punches)}
            <span className="block text-xs text-muted-foreground">{L("App::WeComNoRecord:UnwrittenHint")}</span>
          </>
        )}
      </TableCell>
      {props.showAction ? (
        <TableCell>
          <span className="inline-flex items-center gap-2">
            {props.confirmed ? (
              <StatusBadge status="success">{L("App::WeComNoRecord:Confirmed")}</StatusBadge>
            ) : null}
            {props.canAct ? (
              <Button
                type="button"
                size="sm"
                variant={props.confirmed ? "ghost" : "outline"}
                onClick={() => props.onAct(person)}
              >
                {L(props.confirmed ? "App::WeComNoRecord:Revoke" : "App::ConfirmAction")}
              </Button>
            ) : null}
          </span>
        </TableCell>
      ) : null}
    </TableRow>
  );
}
