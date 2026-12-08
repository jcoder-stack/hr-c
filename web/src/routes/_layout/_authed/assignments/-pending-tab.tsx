import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useNavigate } from "@tanstack/react-router";
import { useMemo, useState } from "react";
import { useGetApiAttendanceAssignmentsScenarios } from "@/api/endpoints/employee-assignment/employee-assignment";
import type { JcStackAttendanceScheduleAssignmentScenarioItemDto } from "@/api/models";
import { GroupCell, shortId } from "@/components/attendance/entity-cells";
import type { LookupOption } from "@/components/attendance/lookups";
import { toDateInput } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Field, FieldLabel } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import {
  ASSIGNMENT_SCENARIO_KEYS,
  scenarioNeedsDays,
  scenarioQueryParams,
} from "@/routes/_layout/_authed/assignments/-assignment-scenarios";

type ScenarioItem = JcStackAttendanceScheduleAssignmentScenarioItemDto;

const ALL_DEPARTMENTS = "__all__";

function ScenarioRow(props: {
  item: ScenarioItem;
  onCreateManual: (employeeId: string) => void;
  onInspect: (employeeId: string) => void;
  onViewRule: (ruleId: string) => void;
}) {
  const L = useLocalization();
  const { item } = props;
  const employeeId = item.employeeId ?? "";
  const expiry = toDateInput(item.expiryDate);

  return (
    <li className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-3">
      <div className="space-y-1">
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <span>{item.employeeName || shortId(employeeId)}</span>
          {item.employeeNo && <span className="text-muted-foreground text-xs">{item.employeeNo}</span>}
        </div>
        <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
          <span>{item.departmentName}</span>
          <span aria-hidden>·</span>
          <GroupCell id={item.currentGroupId ?? undefined} />
          <span aria-hidden>·</span>
          <span className="tabular-nums">{expiry || L("App::AssignmentNoExpiry")}</span>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-1">
        {item.ruleId && (
          <Button type="button" variant="ghost" size="sm" onClick={() => props.onViewRule(item.ruleId as string)}>
            {L("App::AssignmentViewRule")}
          </Button>
        )}
        <Button
          type="button"
          variant="outline"
          size="sm"
          disabled={employeeId === ""}
          onClick={() => props.onCreateManual(employeeId)}
        >
          {L("App::AssignmentCreateManual")}
        </Button>
        <Button type="button" variant="ghost" size="sm" onClick={() => props.onInspect(employeeId)}>
          {L("App::EmployeeAssignmentsView")}
        </Button>
      </div>
    </li>
  );
}

/**
 * 「待处理」：换一个视角看同一批数据——分配页的表格按行看分配，这里按人看谁还没安排好。
 *
 * 场景各有各的必填项（「N 天内到期」要天数），填齐之前不发请求：少一个口径的查询
 * 得到的名单没有意义，不如让筛选栏停在那里等人填完。
 */
export function PendingTab(props: {
  departmentOptions: LookupOption[];
  onCreateManual: (employeeId: string) => void;
  onInspect: (employeeId: string) => void;
}) {
  const L = useLocalization();
  const navigate = useNavigate();
  const [scenario, setScenario] = useState("");
  const [departmentId, setDepartmentId] = useState("");
  const [expiringWithinDays, setExpiringWithinDays] = useState("");

  const query = useMemo(
    () => scenarioQueryParams({ scenario, departmentId, expiringWithinDays }),
    [scenario, departmentId, expiringWithinDays],
  );

  const scenariosQuery = useGetApiAttendanceAssignmentsScenarios(query.params, {
    query: { enabled: query.ready },
  });

  const viewRule = (ruleId: string) => {
    void navigate({ to: "/assignment-rules", search: { open: ruleId } });
  };

  const items = scenariosQuery.data?.items ?? [];

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-end gap-3">
        <Field className="w-64">
          <FieldLabel htmlFor="scenario">{L("App::AssignmentScenario")}</FieldLabel>
          <Select value={scenario} onValueChange={setScenario}>
            <SelectTrigger id="scenario">
              <SelectValue placeholder={L("App::AssignmentScenario")} />
            </SelectTrigger>
            <SelectContent>
              {Object.entries(ASSIGNMENT_SCENARIO_KEYS).map(([value, key]) => (
                <SelectItem key={value} value={value}>
                  {L(key)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>

        <Field className="w-56">
          <FieldLabel htmlFor="scenarioDepartment">{L("App::AssignmentDepartment")}</FieldLabel>
          {/* Radix Select 不接受空串当选项值（空串是「未选择」的内部表示），
              「全部」因此用一个哨兵值，转成筛选值时再换回空串。 */}
          <Select
            value={departmentId === "" ? ALL_DEPARTMENTS : departmentId}
            onValueChange={(value) => setDepartmentId(value === ALL_DEPARTMENTS ? "" : value)}
          >
            <SelectTrigger id="scenarioDepartment">
              <SelectValue placeholder={L("App::All")} />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ALL_DEPARTMENTS}>{L("App::All")}</SelectItem>
              {props.departmentOptions.map((option) => (
                <SelectItem key={option.value} value={option.value}>
                  {option.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>

        {scenarioNeedsDays(scenario) && (
          <Field className="w-40">
            <FieldLabel htmlFor="expiringWithinDays">
              {L("App::AssignmentExpiringWithinDays")}
            </FieldLabel>
            <Input
              id="expiringWithinDays"
              inputMode="numeric"
              value={expiringWithinDays}
              onChange={(event) => setExpiringWithinDays(event.target.value)}
            />
          </Field>
        )}
      </div>

      {!query.ready ? (
        <p className="text-muted-foreground text-sm">
          {scenario === ""
            ? L("App::AssignmentScenarioPrompt")
            : L("App::AssignmentExpiringWithinDaysRequired")}
        </p>
      ) : scenariosQuery.isPending ? (
        <Skeleton className="h-40 w-full" />
      ) : scenariosQuery.isError ? (
        <p className="text-sm">{L("Crud:OperationFailed")}</p>
      ) : items.length === 0 ? (
        <p className="text-muted-foreground text-sm">{L("App::AssignmentScenarioNone")}</p>
      ) : (
        <ul className="space-y-2">
          {items.map((item) => (
            <ScenarioRow
              key={item.employeeId}
              item={item}
              onCreateManual={props.onCreateManual}
              onInspect={props.onInspect}
              onViewRule={viewRule}
            />
          ))}
        </ul>
      )}
    </div>
  );
}
