import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { ReactNode } from "react";
import type { JcStackAttendanceDirectoryEmployeeDto } from "@/api/models";
import { JcStackAttendanceDirectoryExternalIdProvider } from "@/api/models";
import { dateOnly } from "@/components/abp/table/column-presets";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { cn } from "@/lib/utils";
import { formatSpan } from "@/routes/_layout/_authed/employees/-employments";
import { departmentPathText, PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { BINDING_SOURCE_KEYS } from "@/routes/_layout/_authed/wecom-accounts/-wecom-accounts";

/** 抽屉里的一块：标题右侧写一次来源，取代原来每块顶上一段灰色说明。 */
function ArchiveSection(props: { title: string; source?: string; children: ReactNode }) {
  return (
    <div className="space-y-3 border-t pt-4">
      <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
        <h3 className="text-sm font-semibold">{props.title}</h3>
        {props.source ? <span className="text-sm text-muted-foreground">{props.source}</span> : null}
      </div>
      {props.children}
    </div>
  );
}

function Fact(props: { label: string; value: string | null | undefined; className?: string }) {
  return (
    <div className="min-w-0 space-y-0.5">
      <dt className="text-sm text-muted-foreground">{props.label}</dt>
      <dd className={cn("text-sm break-words", !props.value && "text-muted-foreground", props.className)}>
        {props.value || "—"}
      </dd>
    </div>
  );
}

function FactGrid(props: { children: ReactNode }) {
  return <dl className="grid grid-cols-2 gap-x-6 gap-y-3">{props.children}</dl>;
}

export interface EmployeeArchiveProps {
  employee: JcStackAttendanceDirectoryEmployeeDto;
  tagNames: string[];
  /** 有权限时才给，缺席即不出按钮（只隐藏不灰显）。 */
  onAdjustPayType?: () => void;
  onUnbind?: () => void;
  showGroupHint: boolean;
}

/** 员工档案的只读分块：任职、计薪与考勤组、花名册资料、企微。工号输入框由页面放在最前面。 */
export function EmployeeArchive(props: EmployeeArchiveProps) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const e = props.employee;
  const spans = e.employments ?? [];
  const departments = departmentPathText(e.departments, e.departmentName, (n) =>
    L("App::EmployeeDepartmentsMore", n),
  ).title.split("\n");
  const wecomAccounts = (e.externalIds ?? []).filter(
    (item) => item.provider === JcStackAttendanceDirectoryExternalIdProvider.NUMBER_0,
  );
  const otherIds = (e.externalIds ?? []).filter(
    (item) => item.provider !== JcStackAttendanceDirectoryExternalIdProvider.NUMBER_0,
  );

  return (
    <>
      <ArchiveSection title={L("App::EmployeeSectionEmployment")} source={L("App::EmployeeSourceRoster")}>
        <FactGrid>
          <Fact label={L("App::EmployeeHireDate")} value={dateOnly(e.hireDate ?? undefined)} className="text-base font-medium tabular-nums" />
          <Fact label={L("App::EmployeeLeaveDate")} value={dateOnly(e.leaveDate ?? undefined)} className="text-base font-medium tabular-nums" />
        </FactGrid>
        {e.isLeaveInferred ? (
          <p className="text-sm text-muted-foreground">{L("App::LeaveInferredHint")}</p>
        ) : null}
        {spans.length > 0 ? (
          <div className="space-y-1">
            <p className="text-sm text-muted-foreground">{L("App::EmploymentSpans")}</p>
            <ul className="space-y-1">
              {spans.map((span, index) => (
                <li
                  // biome-ignore lint/suspicious/noArrayIndexKey: 任职段只读展示、按时间排好，不重排
                  key={index}
                  className={cn(
                    "flex items-center gap-2 text-sm tabular-nums",
                    span.leaveDate ? "text-muted-foreground" : undefined,
                  )}
                >
                  <span
                    aria-hidden
                    className={cn("size-2 rounded-full", span.leaveDate ? "bg-muted-foreground" : "bg-status-success")}
                  />
                  {formatSpan(span, L("App::EmploymentOngoing"))}
                </li>
              ))}
            </ul>
          </div>
        ) : null}
      </ArchiveSection>

      <ArchiveSection title={L("App::EmployeeSectionPay")}>
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border p-3">
          <div className="space-y-0.5">
            <p className="text-sm text-muted-foreground">{L("App::EmployeePayType")}</p>
            <p className={cn("text-base font-medium", e.payType == null && "text-muted-foreground")}>
              {e.payType == null ? "—" : L(PAY_TYPE_KEYS[e.payType] ?? String(e.payType))}
            </p>
          </div>
          {props.onAdjustPayType ? (
            <Button type="button" variant="outline" size="sm" onClick={props.onAdjustPayType}>
              {L("App::AdjustPayTypeTitle")}
            </Button>
          ) : null}
        </div>
        <FactGrid>
          <Fact label={L("App::EmployeeRosterGroup")} value={e.rosterGroupName} />
          <Fact label={L("App::EmployeeExternalGroup")} value={e.externalGroupName} />
          <Fact label={L("App::EmployeeExternalShift")} value={e.externalShiftText} />
        </FactGrid>
        {props.showGroupHint ? <p className="text-sm text-muted-foreground">{L("App::EmployeeGroupHint")}</p> : null}
      </ArchiveSection>

      <ArchiveSection title={L("App::EmployeeSectionRoster")} source={L("App::EmployeeSourceRoster")}>
        <dl className="space-y-0.5">
          <dt className="text-sm text-muted-foreground">{L("App::EmployeeDepartment")}</dt>
          {departments.map((line, index) => (
            // biome-ignore lint/suspicious/noArrayIndexKey: 两个部门可能同名同路径，按下标即可
            <dd key={index} className="text-sm">
              {line}
            </dd>
          ))}
        </dl>
        <FactGrid>
          <Fact label={L("App::EmployeeTitle")} value={e.title} />
          <Fact label={L("App::EmployeeArchiveNo")} value={e.archiveNo} />
          <Fact label={L("App::EmployeeGrade")} value={e.grade} />
          <Fact label={L("App::EmployeeGender")} value={e.gender} />
          <Fact label={L("App::EmployeeFactory")} value={e.factory} />
          <Fact label={L("App::EmployeeLaborEntity")} value={e.laborEntity} />
        </FactGrid>
      </ArchiveSection>

      <ArchiveSection title={L("App::EmployeeSectionWecom")} source={L("App::EmployeeSourceWecom")}>
        {wecomAccounts.length === 0 && otherIds.length === 0 ? (
          <Fact label={L("App::EmployeeExternalIds")} value={undefined} />
        ) : (
          [...wecomAccounts, ...otherIds].map((item) => {
            const facts = [
              item.bindingSource !== undefined && BINDING_SOURCE_KEYS[item.bindingSource]
                ? L(BINDING_SOURCE_KEYS[item.bindingSource])
                : null,
              item.matchedName ? L("App::EmployeeExternalMatchedName", item.matchedName) : null,
              item.boundAt ? L("App::EmployeeExternalBoundAt", formatInstant(item.boundAt, timeZone)) : null,
            ].filter((part): part is string => Boolean(part));
            const isWecom = item.provider === JcStackAttendanceDirectoryExternalIdProvider.NUMBER_0;
            return (
              <div key={`${item.provider}-${item.value}`} className="space-y-1 rounded-lg border p-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <span className="text-base font-medium break-all">{item.value}</span>
                  {isWecom && props.onUnbind ? (
                    <Button type="button" variant="ghost" size="sm" className="text-destructive" onClick={props.onUnbind}>
                      {L("App::EmployeeUnbind")}
                    </Button>
                  ) : null}
                </div>
                {facts.length > 0 ? <p className="text-sm text-muted-foreground">{facts.join(" · ")}</p> : null}
              </div>
            );
          })
        )}
        <div className="space-y-1">
          <p className="text-sm text-muted-foreground">{L("App::EmployeeTags")}</p>
          {props.tagNames.length === 0 ? (
            <p className="text-sm text-muted-foreground">—</p>
          ) : (
            <div className="flex flex-wrap gap-1.5">
              {props.tagNames.map((name) => (
                <span key={name} className="rounded-md border bg-muted px-2 py-0.5 text-sm">
                  {name}
                </span>
              ))}
            </div>
          )}
        </div>
      </ArchiveSection>
    </>
  );
}
