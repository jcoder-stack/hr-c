import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { Download, RefreshCw } from "lucide-react";
import { createContext, useContext, useEffect, useMemo, useState } from "react";
import { toast } from "sonner";
import { getGetApiAttendanceAssignmentsQueryKey } from "@/api/endpoints/employee-assignment/employee-assignment";
import {
  getGetApiAttendancePeriodsCodeSetupIssuesQueryKey,
  useGetApiAttendancePeriodsCodeSetupIssues,
  usePostApiAttendancePeriodsCodeInspect,
} from "@/api/endpoints/period/period";
import type { JcStackAttendanceSettlementSetupIssueDto as SetupIssueDto } from "@/api/models";
import { JcStackAttendanceSettlementSetupIssueType } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { AssignmentSourceBadge } from "@/components/attendance/entity-cells";
import { exportUrl } from "@/components/attendance/download";
import {
  useAttendanceGroupOptions,
  useAttendanceGroupWorkPatternTypes,
} from "@/components/attendance/lookups";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { AttendancePermissions } from "@/permissions";
import {
  AssignGroupOnlyDialog,
  PrioritiseDialog,
} from "@/routes/_layout/_authed/periods/$code/-conflict-dialogs";
import { usePeriodInspection } from "@/routes/_layout/_authed/periods/-period-inspection";
import {
  errorCodeLocalizationKey,
  issueTarget,
  mismatchAdviceKey,
  LEAVE_TO_CONFIRM,
  RULE_CONFLICT,
  rosterGroupNameText,
  sameConflictCount,
  SETUP_ISSUE_TYPE_KEYS,
  setupIssueSubject,
  showSetupIssueSignals,
  sortSetupIssues,
} from "@/routes/_layout/_authed/periods/-setup-issues";

export const Route = createFileRoute("/_layout/_authed/periods/$code/setup-issues")({
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: SetupIssuesPage,
});

/** 查询表单的值是字符串，端点的 `Type` 是数字枚举；照生成的成员表回查，免去一次裸 cast。 */
const SETUP_ISSUE_TYPE_VALUES = Object.values(JcStackAttendanceSettlementSetupIssueType);

/** `createCrudService` 的行类型要求带可选 `id`，而一行配置异常是一段区间的聚合、后端没给主键。
 *  补一个永不赋值的可选 `id`，表格按行号取 key；`sameConflictCount` 是「同样冲突的还有 n 人」，
 *  在切页之前、对端点返回的完整结果集算好挂在行上（见 createSetupIssueListHook）——算完再切页，
 *  不然「还有 n 人」在第 2 页起就只数得到同一页的其他行，人数会比实际少。 */
type SetupIssueRow = SetupIssueDto & { id?: string; sameConflictCount?: number };

/**
 * 「规则冲突」行的两个动作触发器；`columns` 必须留在模块级保持引用稳定
 * （列定义随渲染重建会让表格重置状态），单元格改用 context 拿这些随渲染变化的值，
 * 而不是把它们塞进列定义本身。
 */
interface SetupIssuesActions {
  onPrioritise: (row: SetupIssueRow) => void;
  onAssignGroupOnly: (row: SetupIssueRow) => void;
}
const SetupIssuesActionsContext = createContext<SetupIssuesActions | null>(null);
function useSetupIssuesActions(): SetupIssuesActions {
  const ctx = useContext(SetupIssuesActionsContext);
  if (!ctx) throw new Error("SetupIssuesActionsContext provider missing");
  return ctx;
}

/** 端点的 `code` 是路径参数，不能像别的列表页那样把 hook 提到模块级：这里按 `code` 造一个。
 *  端点返回不分页的 `ListResultDto`，排好序后按 SkipCount/MaxResultCount 客户端切片喂给
 *  `useAbpTable`，否则页脚翻页不动数据。 */
function createSetupIssueListHook(code: string, onProbeFailed: (failed: boolean) => void) {
  return function useSetupIssueList(params: ListParams) {
    const type = SETUP_ISSUE_TYPE_VALUES.find((value) => String(value) === params.Type);
    const query = useGetApiAttendancePeriodsCodeSetupIssues(
      code,
      type === undefined ? {} : { Type: type },
    );
    useEffect(() => {
      onProbeFailed(query.data?.probeFailed === true);
    }, [query.data, onProbeFailed]);
    // 「同样冲突的还有 n 人」要对端点返回的整份结果集算，不能等切成当前页之后再算——
    // 否则翻到第 2 页起，「还有 n 人」就只数得到同一页里的其他行。
    const items: SetupIssueRow[] = useMemo(() => {
      const sorted = sortSetupIssues(query.data?.items ?? []);
      return sorted.map((row) => ({ ...row, sameConflictCount: sameConflictCount(sorted, row) }));
    }, [query.data]);
    const skip = params.SkipCount;
    const take = params.MaxResultCount;
    const pageItems = useMemo(() => items.slice(skip, skip + take), [items, skip, take]);
    return { ...query, data: { items: pageItems, totalCount: items.length } };
  };
}

/** 有员工按现有样式显示姓名与工号；企微账号未绑定员工时改显账号与「看到的姓名」，
 *  两者都没有（理论上不会发生）不渲染。 */
function EmployeeCell(props: {
  employeeId?: string | null;
  employeeName?: string | null;
  employeeNo?: string | null;
  weComAccount?: string | null;
  seenNames?: string[] | null;
}) {
  const L = useLocalization();
  const subject = setupIssueSubject(props);
  if (!subject) return null;
  if (subject.kind === "employee") {
    return (
      <div>
        <span>{subject.name}</span>
        {subject.no ? <span className="ml-2 text-muted-foreground tabular-nums">{subject.no}</span> : null}
      </div>
    );
  }
  return (
    <div>
      <span>{subject.account}</span>
      {subject.seenNames.length > 0 ? (
        <span className="block text-xs text-muted-foreground">
          {L("App::SetupIssueSeenNames")}: {subject.seenNames.join(", ")}
        </span>
      ) : null}
    </div>
  );
}

/** 打卡与申请两个信号并排显示：两个都为「否」说明这人整段没有考勤痕迹，
 *  HR 据此判断是真漏配还是离职/未入职。无员工绑定的行后端从不写这两个信号，
 *  照常渲染会显示成「否/否」误导 HR，因此不渲染。 */
function SignalsCell(props: {
  employeeId?: string | null;
  hasPunches?: boolean;
  hasRequests?: boolean;
}) {
  const L = useLocalization();
  if (!showSetupIssueSignals(props.employeeId)) return <span>—</span>;
  const yes = L("Table:Yes");
  const no = L("Table:No");
  return (
    <span>
      {props.hasPunches ? yes : no} / {props.hasRequests ? yes : no}
    </span>
  );
}

/** 单段是常态，不显示避免噪音。 */
function DaysCell(props: {
  missingDays: number | null | undefined;
  segments: number | null | undefined;
}) {
  const L = useLocalization();
  const { missingDays, segments } = props;
  return (
    <span className="tabular-nums">
      {missingDays || ""}
      {missingDays && segments && segments > 1 ? (
        <span className="ml-1 text-xs text-muted-foreground">
          {L("App::SetupIssueSegments", segments)}
        </span>
      ) : null}
    </span>
  );
}

/**
 * 规则冲突：逐条列出涉事规则（目标名 → 考勤组，优先级），外加「同样冲突的还有 n 人」——
 * 部门规则与标签规则共用这一类，结构化的 `conflictingRules` 比旧的 ruleName/assignedGroupName
 * 拼接字符串更适合逐条展示，因此这一类不复用下面 ReasonCell 的通用渲染。
 */
function ConflictRulesCell(props: { row: SetupIssueRow }) {
  const L = useLocalization();
  const rules = props.row.conflictingRules ?? [];
  if (rules.length === 0) return null;
  const same = props.row.sameConflictCount ?? 0;
  return (
    <div className="space-y-0.5">
      {rules.map((rule) => (
        <div key={rule.ruleId} className="text-xs">
          <span>{rule.targetName || "—"}</span>
          <span aria-hidden> → </span>
          <span>{rule.attendanceGroupName || "—"}</span>
          <span className="ml-1 text-muted-foreground tabular-nums">
            {L("App::SetupIssueConflictPriority", rule.priority ?? 0)}
          </span>
        </div>
      ))}
      {same > 0 && (
        <p className="text-muted-foreground text-xs">{L("App::SetupIssueSameConflictCount", same)}</p>
      )}
    </div>
  );
}

/** 错误码走后端 `Attendance` 资源。命中不了时 `L()` 原样返回键，那时退回显示原始码，
 *  不让 HR 看到一串 `Attendance::Attendance:0102xx`。类型 6（规则与分配不一致）额外带上系统分配
 *  的来源徽标与处理建议；类型 9（花名册考勤组找不到）显示花名册原文，没有原文说明已被后续花名册
 *  覆盖；类型 11（未处理的未绑定账号）显示暂存行数。 */
function ReasonCell(props: { row: SetupIssueRow }) {
  const L = useLocalization();
  const { row } = props;
  const { type, errorCode, detail, ruleName, assignedGroupName, assignedSource, rosterGroupName, pendingRowCount } =
    row;
  const key = errorCode ? errorCodeLocalizationKey(errorCode) : "";
  const text = errorCode ? L(key) : "";
  if (type === 9) {
    const groupName = rosterGroupNameText(rosterGroupName);
    return (
      <span className="text-xs text-muted-foreground">
        {L("App::SetupIssueRosterGroupName")}:{" "}
        {"raw" in groupName ? groupName.raw : L("App::SetupIssueRosterGroupOverwritten")}
      </span>
    );
  }
  if (type === LEAVE_TO_CONFIRM) {
    return (
      <span className="text-xs text-muted-foreground">
        {L("App::SetupIssueLeaveToConfirm", row.gapFrom ?? "—", row.gapTo ?? "—")}
      </span>
    );
  }
  if (type === 11) {
    return (
      <span className="text-xs text-muted-foreground">
        {L("App::SetupIssuePendingRows", pendingRowCount ?? 0)}
      </span>
    );
  }
  if (!errorCode && !ruleName && !assignedGroupName) return null;
  const adviceKey = type === 6 ? mismatchAdviceKey(assignedSource) : undefined;
  return (
    <div>
      {errorCode ? <span>{text === key ? errorCode : text}</span> : null}
      {detail ? <span className="block text-xs text-muted-foreground">{detail}</span> : null}
      {ruleName || assignedGroupName ? (
        <span className="block text-xs text-muted-foreground">
          {L("App::SetupIssueRuleName")}: {ruleName || "—"} / {L("App::SetupIssueAssignedGroup")}:{" "}
          {assignedGroupName || "—"}
          {type === 6 && assignedSource !== null && assignedSource !== undefined ? (
            <span className="ml-2 inline-flex items-center gap-1 align-middle">
              <AssignmentSourceBadge source={assignedSource} />
            </span>
          ) : null}
        </span>
      ) : null}
      {adviceKey ? <span className="block text-xs text-muted-foreground">{L(adviceKey)}</span> : null}
    </div>
  );
}

/** 规则冲突不是一条链接能打发的：需要先选让谁赢、或者干脆绕开规则单独给这个人定组，
 *  两个都是有副作用的动作，按钮只在有分配规则权限时显示——只隐藏不灰显。 */
function ConflictFixActions(props: { row: SetupIssueRow }) {
  const L = useLocalization();
  const { onPrioritise, onAssignGroupOnly } = useSetupIssuesActions();
  const rules = props.row.conflictingRules ?? [];
  if (rules.length === 0) return null;
  return (
    <PermissionGuard policy={AttendancePermissions.Assignments.Update}>
      <div className="flex flex-wrap gap-2">
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={() => onPrioritise(props.row)}
          disabled={rules.length < 2}
        >
          {L("App::SetupIssuePrioritiseRule")}
        </Button>
        <Button type="button" size="sm" variant="ghost" onClick={() => onAssignGroupOnly(props.row)}>
          {L("App::SetupIssueAssignGroupOnly")}
        </Button>
      </div>
    </PermissionGuard>
  );
}

function FixCell(props: { row: SetupIssueRow }) {
  const L = useLocalization();
  const { row } = props;
  if (row.type === RULE_CONFLICT) return <ConflictFixActions row={row} />;
  const target = issueTarget(row);
  if (!target) return null;
  return (
    <Link
      to={target.to}
      search={target.search}
      className="underline-offset-4 hover:underline whitespace-nowrap"
    >
      {L("App::SetupIssueFix")}
    </Link>
  );
}

const col = createAbpColumns<SetupIssueRow>();
const columns = [
  col.enum("type", "App::SetupIssueType", {
    map: SETUP_ISSUE_TYPE_KEYS,
    enableSorting: false,
  }),
  col.display({
    id: "employee",
    header: columnHeader("App::SetupIssueEmployee"),
    cell: ({ row }) => (
      <EmployeeCell
        employeeId={row.original.employeeId}
        employeeName={row.original.employeeName}
        employeeNo={row.original.employeeNo}
        weComAccount={row.original.weComAccount}
        seenNames={row.original.seenNames}
      />
    ),
  }),
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  col.text("departmentName", "App::SetupIssueDepartment", { enableSorting: false }),
  col.text("externalGroupName", "App::SetupIssueExternalGroup", { enableSorting: false }),
  col.display({
    id: "signals",
    header: columnHeader("App::SetupIssueSignals"),
    cell: ({ row }) => (
      <SignalsCell
        employeeId={row.original.employeeId}
        hasPunches={row.original.hasPunches}
        hasRequests={row.original.hasRequests}
      />
    ),
  }),
  col.display({
    id: "range",
    header: columnHeader("App::SetupIssueRange"),
    cell: ({ row }) => {
      const from = row.original.gapFrom;
      const to = row.original.gapTo;
      // 离职待确认的两个日期不是一段区间，写在原因里
      if (row.original.type === LEAVE_TO_CONFIRM || (!from && !to)) return "—";
      return (
        <span className="tabular-nums">
          {from || "—"} – {to || "—"}
        </span>
      );
    },
  }),
  col.display({
    id: "missingDays",
    header: columnHeader("App::SetupIssueMissingDays"),
    cell: ({ row }) => (
      <DaysCell missingDays={row.original.missingDays} segments={row.original.segments} />
    ),
  }),
  col.display({
    id: "reason",
    header: columnHeader("App::SetupIssueReason"),
    cell: ({ row }) =>
      row.original.type === RULE_CONFLICT ? (
        <ConflictRulesCell row={row.original} />
      ) : (
        <ReasonCell row={row.original} />
      ),
  }),
  col.display({
    id: "fix",
    header: columnHeader("App::SetupIssueFix"),
    cell: ({ row }) => <FixCell row={row.original} />,
  }),
];

function SetupIssuesPage() {
  const L = useLocalization();
  const { code } = Route.useParams();
  const [probeFailed, setProbeFailed] = useState(false);
  const queryClient = useQueryClient();
  const groupOptions = useAttendanceGroupOptions();
  const groupWorkPatternTypes = useAttendanceGroupWorkPatternTypes();

  const service = useMemo(
    () =>
      createCrudService({
        useList: createSetupIssueListHook(code, setProbeFailed),
        listKey: () => getGetApiAttendancePeriodsCodeSetupIssuesQueryKey(code),
        policy: AttendancePermissions.Periods.Default,
        supportsFilter: false,
      }),
    [code],
  );

  const typeOptions = useMemo(
    () =>
      Object.entries(SETUP_ISSUE_TYPE_KEYS).map(([value, entry]) => ({
        value,
        label: L(entry),
      })),
    [L],
  );

  const t = useAbpTable(service, { columns, query: { defaults: { Type: "" } } });

  const [prioritiseRow, setPrioritiseRow] = useState<SetupIssueRow | null>(null);
  const [assignGroupRow, setAssignGroupRow] = useState<SetupIssueRow | null>(null);

  const afterConflictResolved = () => {
    void queryClient.invalidateQueries({ queryKey: service.listKey() });
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentsQueryKey() });
  };

  const { beginWait, cancelWait } = usePeriodInspection(code);
  const inspect = usePostApiAttendancePeriodsCodeInspect();
  const showBackendError = useBackendErrorToast();
  const onInspect = () => {
    beginWait();
    inspect.mutate(
      { code },
      {
        onSuccess: () => {
          toast.success(L("App::WorkbenchInspectStarted"));
          void queryClient.invalidateQueries({ queryKey: service.listKey() });
        },
        onError: (error) => {
          cancelWait();
          showBackendError(error);
        },
      },
    );
  };

  const actions: SetupIssuesActions = {
    onPrioritise: setPrioritiseRow,
    onAssignGroupOnly: setAssignGroupRow,
  };

  // 候选考勤组：冲突双方的组在前（按行里出现的顺序去重），其余组照 useAttendanceGroupOptions
  // 原有顺序跟在后面——HR 十有八九就是要在这两组里选一个。标签从 groupOptions 里按 id 查，
  // 与其余选项同一套「CODE · 名称」格式；查不到（理论上不会发生，组不会被物理删除）才退回
  // conflictingRules 自带的裸名字。
  const assignGroupOptions = useMemo(() => {
    if (!assignGroupRow) return groupOptions;
    const conflictIds = new Set<string>();
    const conflictOptions = (assignGroupRow.conflictingRules ?? []).flatMap((rule) => {
      if (!rule.attendanceGroupId || conflictIds.has(rule.attendanceGroupId)) return [];
      conflictIds.add(rule.attendanceGroupId);
      const matched = groupOptions.find((option) => option.value === rule.attendanceGroupId);
      return [
        {
          value: rule.attendanceGroupId,
          label: matched?.label ?? rule.attendanceGroupName ?? rule.attendanceGroupId,
        },
      ];
    });
    return [...conflictOptions, ...groupOptions.filter((option) => !conflictIds.has(option.value))];
  }, [assignGroupRow, groupOptions]);

  return (
    <section className="space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::SetupIssues")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">{code}</p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-3">
          <PermissionGuard policy={AttendancePermissions.Periods.Inspect}>
            <Button variant="outline" size="sm" disabled={inspect.isPending} onClick={onInspect}>
              <RefreshCw width={14} height={14} />
              {L("App::WorkbenchInspect")}
            </Button>
          </PermissionGuard>
          <PermissionGuard policy={AttendancePermissions.Periods.Export}>
            {/* 不带 download：错误响应没有 content-disposition，交给浏览器按内容类型展示，
             *  而不是一律存成叫 "export" 的文件。 */}
            <Button asChild variant="outline" size="sm">
              <a href={exportUrl("setup-issues", code)}>
                <Download width={14} height={14} />
                {L("App::SetupIssueExport")}
              </a>
            </Button>
          </PermissionGuard>
          <Link
            to="/periods/$code"
            params={{ code }}
            className="text-sm text-muted-foreground underline-offset-4 hover:underline"
          >
            {L("App::BackToWorkbench")}
          </Link>
        </div>
      </div>

      {probeFailed ? (
        <Alert>
          <AlertDescription>{L("App::SetupIssueProbeFailed")}</AlertDescription>
        </Alert>
      ) : null}

      <SetupIssuesActionsContext.Provider value={actions}>
        <t.Table empty={L("App::SetupIssueEmpty")}>
          <t.QueryForm>
            <t.queryForm.AppField name="Type">
              {(field) => (
                <field.ComboboxField
                  label={L("App::SetupIssueType")}
                  options={typeOptions}
                  placeholder={L("App::All")}
                />
              )}
            </t.queryForm.AppField>
          </t.QueryForm>
        </t.Table>
      </SetupIssuesActionsContext.Provider>

      <PrioritiseDialog
        open={prioritiseRow !== null}
        onOpenChange={(open) => {
          if (!open) setPrioritiseRow(null);
        }}
        rules={prioritiseRow?.conflictingRules ?? []}
        onApplied={afterConflictResolved}
      />

      <AssignGroupOnlyDialog
        open={assignGroupRow !== null}
        onOpenChange={(open) => {
          if (!open) setAssignGroupRow(null);
        }}
        employeeId={assignGroupRow?.employeeId ?? ""}
        employeeName={assignGroupRow?.employeeName ?? undefined}
        groupOptions={assignGroupOptions}
        groupWorkPatternTypes={groupWorkPatternTypes}
        defaultEffectiveDate={assignGroupRow?.gapFrom?.slice(0, 10) ?? ""}
        onApplied={afterConflictResolved}
      />
    </section>
  );
}
