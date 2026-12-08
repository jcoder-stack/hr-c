import { useLocalization } from "@jcoder-stack/abp-react/react";
import { keepPreviousData } from "@tanstack/react-query";
import { useEffect, useMemo } from "react";
import {
  getGetApiAttendanceOvertimeMachineIssuesQueryKey,
  useGetApiAttendanceOvertimeMachineIssues,
  useGetApiAttendanceOvertimeMachineRules,
} from "@/api/endpoints/overtime-machine/overtime-machine";
import type {
  GetApiAttendanceOvertimeMachineIssuesParams,
  JcStackAttendanceOvertimeMachineOvertimeMachineIssue as Issue,
  JcStackAttendanceOvertimeMachineOvertimeMachineIssueCountDto as IssueCountDto,
  JcStackAttendanceOvertimeMachineOvertimeMachineIssueDayDto as IssueDayDto,
} from "@/api/models";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useAttendanceGroupOptions, useDepartmentOptions } from "@/components/attendance/lookups";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { AttendancePermissions } from "@/permissions";
import {
  clockText,
  dayKindKey,
  ISSUE_HINT_KEYS,
  ISSUE_KEYS,
  issueTone,
  MACHINE_ISSUE,
} from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { MachineEmployeeLink, NoRulesAlert, useMachinePeriod } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-parts";
import { dayOfWeek, WEEKDAY_KEYS } from "@/routes/_layout/_authed/periods/$code/-overtime-review";

/** 一人一天一行，DTO 没有 `id`，补一个当行键。 */
type Row = IssueDayDto & { id?: string };

interface Range {
  from: string;
  to: string;
}

const PREVIOUS = { query: { placeholderData: keepPreviousData } };

function toParams(params: Record<string, unknown>, range: Range): GetApiAttendanceOvertimeMachineIssuesParams {
  const text = (key: string) => {
    const value = params[key];
    return typeof value === "string" && value !== "" ? value : undefined;
  };
  const issue = text("Issue");
  return {
    From: range.from,
    To: range.to,
    DepartmentId: text("DepartmentId"),
    AttendanceGroupId: text("AttendanceGroupId"),
    Issue: issue === undefined ? undefined : (Number(issue) as Issue),
    Filter: text("Filter"),
    Sorting: text("Sorting"),
    SkipCount: Number(params.SkipCount ?? 0),
    MaxResultCount: Number(params.MaxResultCount ?? 0),
  };
}

function createListHook(range: Range) {
  return function useOvertimeMachineIssueList(params: ListParams) {
    const query = useGetApiAttendanceOvertimeMachineIssues(toParams(params, range), PREVIOUS);
    const items = useMemo<Row[]>(
      () => (query.data?.items ?? []).map((row) => ({ ...row, id: `${row.employeeId}|${row.date}` })),
      [query.data],
    );
    return { ...query, data: { items, totalCount: query.data?.totalCount ?? 0 } };
  };
}

function DateCell({ row }: { row: Row }) {
  const L = useLocalization();
  const date = row.date ?? "";
  const kind = dayKindKey(row);
  return (
    <span className="whitespace-nowrap tabular-nums">
      {date}
      <span className="ml-2 text-muted-foreground">
        {date ? L(WEEKDAY_KEYS[dayOfWeek(date)]) : null}
        {kind ? ` · ${L(kind)}` : null}
      </span>
    </span>
  );
}

function PunchesCell({ row }: { row: Row }) {
  const L = useLocalization();
  const nextDay = L("App::NextDay");
  return (
    <span className="tabular-nums">
      {(row.punches ?? []).map((punch) => clockText(punch, row.date ?? "", nextDay)).join(L("App::ListSeparator"))}
    </span>
  );
}

function StartTimeCell({ row }: { row: Row }) {
  const L = useLocalization();
  return (
    <span className="tabular-nums">
      {row.ruleStartTime ? clockText(row.ruleStartTime, row.date ?? "", L("App::NextDay")) : "—"}
    </span>
  );
}

function IssueCell({ issue }: { issue: number }) {
  const L = useLocalization();
  const key = ISSUE_KEYS[issue];
  return key ? <StatusBadge status={issueTone(issue)}>{L(key)}</StatusBadge> : null;
}

function EmployeeCell({ row }: { row: Row }) {
  const period = useMachinePeriod();
  return <MachineEmployeeLink employeeId={row.employeeId} name={row.name} account={row.weComAccount} period={period} />;
}

const col = createAbpColumns<Row>();

/** 列 id 就是发给后端的排序字段名。 */
const columns: TableColumnDef<Row>[] = [
  {
    accessorKey: "name",
    header: columnHeader("App::SummaryEmployee"),
    cell: ({ row }) => <EmployeeCell row={row.original} />,
    enableSorting: true,
  },
  col.text("departmentName", "App::SummaryDepartment", { enableSorting: true }),
  col.text("attendanceGroupName", "App::SummaryAttendanceGroup", { enableSorting: true }),
  {
    accessorKey: "date",
    header: columnHeader("App::DayDate"),
    cell: ({ row }) => <DateCell row={row.original} />,
    enableSorting: true,
  },
  col.display({
    id: "punches",
    header: columnHeader("App::OvertimeMachine:Punches"),
    meta: { className: "whitespace-normal" },
    cell: ({ row }) => <PunchesCell row={row.original} />,
  }),
  col.display({
    id: "ruleStartTime",
    header: columnHeader("App::OvertimeMachine:StartTime"),
    cell: ({ row }) => <StartTimeCell row={row.original} />,
  }),
  {
    accessorKey: "issue",
    header: columnHeader("App::OvertimeMachine:Issue"),
    cell: ({ row }) => <IssueCell issue={row.original.issue ?? MACHINE_ISSUE.None} />,
    enableSorting: true,
  },
];

const QUERY = { defaults: { Issue: "", DepartmentId: "", AttendanceGroupId: "" } };

/** 每种原因一行：什么意思、怎么办。没有规则不算异常，排在最后。 */
const LEGEND = [
  MACHINE_ISSUE.NoSchedule,
  MACHINE_ISSUE.NotEmployed,
  MACHINE_ISSUE.SinglePunchOnRestDay,
  MACHINE_ISSUE.OnlyBeforeStart,
  MACHINE_ISSUE.NoRule,
];

function IssueLegend({ counts }: { counts: IssueCountDto[] | undefined }) {
  const L = useLocalization();
  return (
    <ul className="space-y-1.5 rounded-xl border bg-card px-4 py-3 text-sm">
      {LEGEND.map((issue) => (
        <li key={issue} className="flex flex-wrap items-baseline gap-x-2 gap-y-1">
          <StatusBadge status={issueTone(issue)}>{L(ISSUE_KEYS[issue])}</StatusBadge>
          {counts ? (
            <span className="tabular-nums">
              {L("App::OvertimeMachine:Days", counts.find((count) => count.issue === issue)?.days ?? 0)}
            </span>
          ) : null}
          <span className="text-muted-foreground">{L(ISSUE_HINT_KEYS[issue])}</span>
        </li>
      ))}
    </ul>
  );
}

export function OvertimeMachineIssues(props: {
  range: Range;
  /** 区间内各原因的天数；没取到时不写数。 */
  counts: IssueCountDto[] | undefined;
  onOpenRules: () => void;
}) {
  const L = useLocalization();
  const { from, to } = props.range;
  const departmentOptions = useDepartmentOptions();
  const groupOptions = useAttendanceGroupOptions();
  const rules = useGetApiAttendanceOvertimeMachineRules();
  const noRules = rules.isSuccess && (rules.data.items ?? []).length === 0;

  const service = useMemo(
    () =>
      createCrudService({
        useList: createListHook({ from, to }),
        listKey: () => getGetApiAttendanceOvertimeMachineIssuesQueryKey(),
        policy: AttendancePermissions.Periods.Default,
        supportsFilter: true,
      }),
    [from, to],
  );
  const t = useAbpTable(service, { defaultPageSize: 50, columns, query: QUERY });
  const { resetPaging } = t.state;
  useEffect(() => resetPaging(), [from, to, resetPaging]);

  return (
    <div className="space-y-3">
      {noRules ? <NoRulesAlert onOpenRules={props.onOpenRules} /> : null}
      <IssueLegend counts={props.counts} />
      <t.Table empty={L("App::OvertimeMachine:EmptyIssues")}>
        <t.QueryForm>
          <t.queryForm.AppField name="Issue">
            {(field) => (
              <field.SelectField
                label={L("App::OvertimeMachine:Issue")}
                options={[
                  { value: "", label: L("App::OvertimeMachine:AllIssues") },
                  ...LEGEND.map((issue) => ({ value: String(issue), label: L(ISSUE_KEYS[issue]) })),
                ]}
              />
            )}
          </t.queryForm.AppField>
          <t.queryForm.AppField name="DepartmentId">
            {(field) => (
              <field.ComboboxField
                label={L("App::SummaryDepartment")}
                options={departmentOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>
          <t.queryForm.AppField name="AttendanceGroupId">
            {(field) => (
              <field.ComboboxField
                label={L("App::SummaryAttendanceGroup")}
                options={groupOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>
    </div>
  );
}
