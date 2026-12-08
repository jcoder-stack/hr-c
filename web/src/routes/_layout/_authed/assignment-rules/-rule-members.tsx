import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { useCallback, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceAssignmentRulesIdMembersQueryKey,
  getGetApiAttendanceAssignmentRulesQueryKey,
  useGetApiAttendanceAssignmentRulesIdMembers,
} from "@/api/endpoints/assignment-rule/assignment-rule";
import { getGetApiAttendanceAssignmentsQueryKey } from "@/api/endpoints/employee-assignment/employee-assignment";
import type {
  JcStackAttendanceScheduleAssignmentRuleDto,
  JcStackAttendanceScheduleRuleMemberDto,
} from "@/api/models";
import { EmployeeAssignmentsSheet } from "@/components/attendance/employee-assignments-sheet";
import { GroupCell, shortId } from "@/components/attendance/entity-cells";
import type { ConfirmPlan } from "@/components/attendance/expansion-plan-dialog";
import { useRuleExclusion } from "@/components/attendance/rule-exclusion";
import { toDateInput } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";

type RuleMember = JcStackAttendanceScheduleRuleMemberDto;

function MemberRow(props: { member: RuleMember; actions: ReactNode }) {
  const L = useLocalization();
  const { member } = props;
  return (
    <li className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-3">
      <div className="space-y-1">
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <span>{member.employeeName || shortId(member.employeeId)}</span>
          {member.employeeNo && (
            <span className="text-muted-foreground text-xs">{member.employeeNo}</span>
          )}
        </div>
        <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
          <span>{member.departmentName}</span>
          <span aria-hidden>·</span>
          <GroupCell id={member.currentGroupId ?? undefined} />
          <span aria-hidden>·</span>
          <span className="tabular-nums">
            {toDateInput(member.expiryDate) || L("App::AssignmentNoExpiry")}
          </span>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-1">{props.actions}</div>
    </li>
  );
}

function MemberGroup(props: {
  title: string;
  members: RuleMember[];
  renderActions: (member: RuleMember) => ReactNode;
}) {
  const L = useLocalization();
  return (
    <section className="space-y-2">
      <h3 className="font-medium text-sm">
        {props.title}
        <span className="ml-2 text-muted-foreground tabular-nums">{props.members.length}</span>
      </h3>
      {props.members.length === 0 ? (
        <p className="text-muted-foreground text-sm">{L("App::RuleMembersNone")}</p>
      ) : (
        <ul className="space-y-2">
          {props.members.map((member) => (
            <MemberRow key={member.employeeId} member={member} actions={props.renderActions(member)} />
          ))}
        </ul>
      )}
    </section>
  );
}

/**
 * 规则的成员页签：这条规则今天管着谁、谁被排除了、谁被手工分配压住了。
 *
 * 「排除」「恢复」都先用改过排除名单的 DTO 调预览，确认后才动真格——改排除名单会立刻
 * 对账分配，影响面和改规则本身一样大。
 */
export function RuleMembersTab(props: {
  rule: JcStackAttendanceScheduleAssignmentRuleDto;
  confirm: ConfirmPlan["confirm"];
}) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const canUpdate = can(AttendancePermissions.Assignments.Update);
  const canCreate = can(AttendancePermissions.Assignments.Create);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const ruleId = props.rule.id ?? "";
  const [viewEmployeeId, setViewEmployeeId] = useState<string | undefined>(undefined);

  const membersQuery = useGetApiAttendanceAssignmentRulesIdMembers(ruleId, {
    query: { enabled: ruleId !== "" },
  });

  const afterChange = useCallback(() => {
    void queryClient.invalidateQueries({
      queryKey: getGetApiAttendanceAssignmentRulesIdMembersQueryKey(ruleId),
    });
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentRulesQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceAssignmentsQueryKey() });
    toast.success(L("Crud:Saved"));
  }, [queryClient, ruleId, L]);

  const exclusion = useRuleExclusion({ confirm: props.confirm, onApplied: afterChange });
  const changeMembership = (member: RuleMember, action: "exclude" | "restore") => {
    const target = { rule: props.rule, employeeId: member.employeeId ?? "" };
    if (action === "exclude") exclusion.exclude(target);
    else exclusion.restore(target);
  };

  const pending = exclusion.pending;

  const viewAction = (member: RuleMember) => (
    <Button type="button" variant="ghost" size="sm" onClick={() => setViewEmployeeId(member.employeeId)}>
      {L("App::EmployeeAssignmentsTitle")}
    </Button>
  );

  if (membersQuery.isPending) return <Skeleton className="h-40 w-full" />;
  if (membersQuery.isError) return <p className="text-sm">{L("Crud:OperationFailed")}</p>;

  const members = membersQuery.data;

  return (
    <div className="space-y-6">
      <MemberGroup
        title={L("App::RuleMembersAssigned")}
        members={members?.assigned ?? []}
        renderActions={(member) => (
          <>
            {canUpdate && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={pending}
                onClick={() => changeMembership(member, "exclude")}
              >
                {L("App::RuleExclude")}
              </Button>
            )}
            {viewAction(member)}
          </>
        )}
      />

      <MemberGroup
        title={L("App::RuleMembersExcluded")}
        members={members?.excluded ?? []}
        renderActions={(member) => (
          <>
            {canUpdate && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                disabled={pending}
                onClick={() => changeMembership(member, "restore")}
              >
                {L("App::RuleRestore")}
              </Button>
            )}
            {canCreate && (
              <Button
                type="button"
                variant="ghost"
                size="sm"
                onClick={() =>
                  void navigate({
                    to: "/assignments",
                    search: { create: 1, employeeId: member.employeeId },
                  })
                }
              >
                {L("App::AssignmentCreateTitle")}
              </Button>
            )}
          </>
        )}
      />

      <MemberGroup
        title={L("App::RuleMembersOverridden")}
        members={members?.overriddenByManual ?? []}
        renderActions={viewAction}
      />

      <EmployeeAssignmentsSheet
        employeeId={viewEmployeeId}
        open={viewEmployeeId !== undefined}
        onOpenChange={(open) => {
          if (!open) setViewEmployeeId(undefined);
        }}
      />
    </div>
  );
}
