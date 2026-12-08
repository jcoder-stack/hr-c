import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { ReactNode } from "react";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { SETTLEMENT_MODE_KEYS } from "@/components/attendance/settlement-mode";
import { FormCard } from "@/components/form/form-card";
import { cn } from "@/lib/utils";
import { ROUNDING_MODE_KEYS } from "@/routes/_layout/_authed/request-policies/-request-policy-form";
import {
  type AttendanceGroupFormValues,
  candidateWindow,
  formatClock,
  OVERTIME_CATEGORY_KEYS,
  OVERTIME_COMPENSATION_KEYS,
  OVERTIME_ROUNDING_CHOICES,
  type OvertimeRuleValue,
  shiftMatchAllowed,
  WORK_PATTERN_TYPE_KEYS,
  workPatternVisibility,
} from "@/routes/_layout/_authed/attendance-groups/-group-form";
import {
  absenceLadder,
  type AbsenceLadder,
  overtimeDigest,
} from "@/routes/_layout/_authed/attendance-groups/-group-overview";
import {
  PatternGrid,
  patternSummary,
  ShiftChip,
  usePatternWeeks,
} from "@/routes/_layout/_authed/attendance-groups/-pattern-preview";

type Localize = ReturnType<typeof useLocalization>;

function hoursText(L: Localize, hours: number): string {
  return hours > 0 && hours % 24 === 0
    ? L("App::GroupView:HoursDays", hours, hours / 24)
    : L("App::GroupView:Hours", hours);
}

function ladderDigest(L: Localize, ladder: AbsenceLadder, offHintKey: string) {
  if (!ladder.on) return { value: L("App::GroupView:AbsenceOff"), hint: L(offHintKey), off: true };
  return {
    value: L("App::GroupView:AbsenceOn", ladder.grace),
    hint:
      ladder.step <= 1
        ? L("App::GroupView:AbsenceExact")
        : L("App::GroupView:AbsenceStep", ladder.step),
    off: false,
  };
}

function precisionText(L: Localize, rule: OvertimeRuleValue): string {
  if (rule.roundingMinutes === "") return L("App::OvertimeCompensation:NotSet");
  const choice = OVERTIME_ROUNDING_CHOICES.find((item) => item.value === rule.roundingMinutes);
  const precision = choice ? L(choice.key) : L("App::OvertimeRoundingOther", rule.roundingMinutes);
  if (rule.roundingMinutes === "0" || rule.roundingMode === "") return precision;
  const comma = L("App::GroupView:Comma");
  const mode = `${precision}${comma}${L(ROUNDING_MODE_KEYS[Number(rule.roundingMode)] ?? "")}`;
  return Number.isNaN(rule.roundingToleranceMinutes)
    ? mode
    : `${mode}${comma}${L("App::GroupView:ToleranceOf", rule.roundingToleranceMinutes)}`;
}

function overtimeFields(L: Localize): { label: string; text: (rule: OvertimeRuleValue) => string }[] {
  const minutes = (value: number) =>
    Number.isNaN(value) ? L("App::GroupView:NotSet") : L("App::GroupView:Minutes", value);
  return [
    {
      label: L("App::OvertimeCompensation"),
      text: (rule) =>
        rule.compensation === ""
          ? L("App::OvertimeCompensation:NotSet")
          : L(OVERTIME_COMPENSATION_KEYS[Number(rule.compensation)] ?? ""),
    },
    {
      label: L("App::OvertimeMultiplier"),
      text: (rule) =>
        Number.isNaN(rule.multiplier) ? L("App::GroupView:NotSet") : `×${rule.multiplier}`,
    },
    { label: L("App::GroupView:Minimum"), text: (rule) => minutes(rule.minimumMinutes) },
    { label: L("App::OvertimeRoundingPrecision"), text: (rule) => precisionText(L, rule) },
    { label: L("App::GroupView:DailyCap"), text: (rule) => minutes(rule.dailyCapMinutes) },
  ];
}

function overtimeLine(L: Localize, rule: OvertimeRuleValue): string {
  const sep = L("App::GroupView:Dot");
  const compensation = overtimeFields(L)[0].text(rule);
  const multiplier = Number.isNaN(rule.multiplier) ? "" : ` ×${rule.multiplier}`;
  const minimum = Number.isNaN(rule.minimumMinutes)
    ? L("App::GroupView:NoMinimum")
    : L("App::GroupView:MinimumOf", rule.minimumMinutes);
  return [`${compensation}${multiplier}`, minimum, precisionText(L, rule)].join(sep);
}

function Pair(props: { label: string; value: string; off?: boolean; note?: string }) {
  return (
    <div className="flex items-baseline justify-between gap-4 border-b py-2">
      <span className="shrink-0 text-sm text-muted-foreground">{props.label}</span>
      <span className={cn("text-right text-sm tabular-nums", props.off && "text-muted-foreground")}>
        {props.value}
        {props.note && <span className="ml-1 text-xs text-muted-foreground">{props.note}</span>}
      </span>
    </div>
  );
}

function Pairs(props: { children: ReactNode }) {
  return <div className="grid gap-x-8 sm:grid-cols-2">{props.children}</div>;
}

function Foot(props: { children: ReactNode }) {
  return <p className="text-sm text-muted-foreground">{props.children}</p>;
}

/**
 * 查看态：先一张「规则一览」把这个组怎么判一屏说完，再分排班、补卡与异常、加班三块看细节。
 * 没开或没配的项是灰字，避免 HR 把「未填写」读成一条规则。
 */
export function GroupOverview(props: {
  values: AttendanceGroupFormValues;
  shiftNames: Record<string, string>;
  shiftLabels: Record<string, string>;
  holidayCalendarLabel: string | undefined;
}) {
  const L = useLocalization();
  const { values, shiftNames, shiftLabels } = props;
  const pattern = values.workPattern;
  const visibility = workPatternVisibility(pattern.type);
  const rows = usePatternWeeks(pattern);
  const match = shiftMatchAllowed(pattern.type) && values.shiftMatch.enabled ? values.shiftMatch.candidates : [];
  const late = ladderDigest(
    L,
    absenceLadder(values.lateAbsenceGraceMinutes, values.lateAbsenceStepMinutes),
    "App::GroupView:LateOffHint",
  );
  const early = ladderDigest(
    L,
    absenceLadder(values.earlyLeaveAbsenceGraceMinutes, values.earlyLeaveAbsenceStepMinutes),
    "App::GroupView:EarlyOffHint",
  );
  const makeupSet = !Number.isNaN(values.makeupDeadlineHours);
  const overtime = overtimeDigest(values.overtimeEnabled, values.overtimeRules);
  const fields = overtimeFields(L);

  const typeLabel = L(WORK_PATTERN_TYPE_KEYS[Number(pattern.type)] ?? "");
  const mainShift = visibility.shift && pattern.shiftId ? (shiftNames[pattern.shiftId] ?? pattern.shiftId) : undefined;
  const summary = patternSummary(L, pattern);
  const anchor =
    visibility.anchor && pattern.anchorDate
      ? `${L(pattern.type === "2" ? "App::AnchorDate" : "App::AnchorMonday")} ${pattern.anchorDate}`
      : undefined;

  const digest = [
    {
      key: "schedule",
      label: L("App::GroupView:Schedule"),
      value: mainShift ? `${typeLabel}${L("App::GroupView:Dot")}${mainShift}` : typeLabel,
      hint: match.length > 0 ? `${summary}${L("App::GroupView:MatchCount", match.length)}` : summary,
      off: false,
    },
    { key: "late", label: L("App::GroupView:Late"), ...late },
    { key: "early", label: L("App::GroupView:Early"), ...early },
    makeupSet
      ? {
          key: "makeup",
          label: L("App::GroupView:Makeup"),
          value: L("App::GroupView:MakeupWithin", hoursText(L, values.makeupDeadlineHours)),
          hint: L("App::GroupView:MakeupExpires"),
          off: false,
        }
      : {
          key: "makeup",
          label: L("App::GroupView:Makeup"),
          value: L("App::GroupView:MakeupUnlimited"),
          hint: L("App::GroupView:MakeupUnlimitedHint"),
          off: true,
        },
    overtime.kind === "off"
      ? {
          key: "overtime",
          label: L("App::GroupView:Overtime"),
          value: L("App::GroupView:OvertimeOff"),
          hint: L("App::GroupView:OvertimeOffHint"),
          off: true,
        }
      : {
          key: "overtime",
          label: L("App::GroupView:Overtime"),
          value: L("App::GroupView:OvertimeOn"),
          hint:
            overtime.kind === "same"
              ? L("App::GroupView:OvertimeSameLine", overtimeLine(L, overtime.rule))
              : L("App::GroupView:OvertimeDiffer"),
          off: false,
        },
    values.generateIssues
      ? {
          key: "issues",
          label: L("App::GroupView:Issues"),
          value: L("App::GroupView:IssuesOn"),
          hint: L("App::GroupView:IssuesOnHint"),
          off: false,
        }
      : {
          key: "issues",
          label: L("App::GroupView:Issues"),
          value: L("App::GroupView:IssuesOff"),
          hint: L("App::GroupView:IssuesOffHint"),
          off: true,
        },
  ];

  const ladderPair = (ladder: AbsenceLadder) =>
    ladder.on ? L("App::GroupView:AbsencePair", ladder.grace, ladder.step) : L("App::GroupView:AbsenceNone");
  const lateLadder = absenceLadder(values.lateAbsenceGraceMinutes, values.lateAbsenceStepMinutes);
  const earlyLadder = absenceLadder(values.earlyLeaveAbsenceGraceMinutes, values.earlyLeaveAbsenceStepMinutes);
  const settlement = Number(values.settlementMode);

  return (
    <>
      <div className="flex flex-wrap items-center gap-2">
        <StatusBadge status={settlement === 0 ? "neutral" : "warning"}>
          {L(SETTLEMENT_MODE_KEYS[settlement] ?? "")}
        </StatusBadge>
        <StatusBadge status="info">{props.holidayCalendarLabel ?? L("App::HolidayCalendarUseDefault")}</StatusBadge>
      </div>

      <FormCard title={L("App::GroupView:Digest")} description={L("App::GroupView:DigestHint")}>
        <div className="-mx-4 -mb-4 grid gap-px overflow-hidden rounded-b-lg border-t bg-border sm:grid-cols-2 lg:grid-cols-3">
          {digest.map((item) => (
            <div key={item.key} className="space-y-1 bg-card p-4">
              <div className="text-xs text-muted-foreground">{item.label}</div>
              <div className={cn("text-base font-medium", item.off && "font-normal text-muted-foreground")}>
                {item.value}
              </div>
              <div className="text-sm text-muted-foreground">{item.hint}</div>
            </div>
          ))}
        </div>
      </FormCard>

      <FormCard title={L("App::GroupView:Schedule")} description={L("App::PatternPreviewHint")}>
        <p className="text-sm">
          <span className="font-medium">{typeLabel}</span>
          {mainShift && L("App::GroupView:WorksShift", mainShift)}
          {L("App::GroupView:Comma")}
          {summary}
          {anchor && L("App::GroupView:Paren", anchor)}
        </p>
        <PatternGrid rows={rows} shiftNames={shiftNames} shiftLabels={shiftLabels} />
        {match.length > 0 ? (
          <div className="-mx-4 -mb-4 overflow-x-auto rounded-b-lg border-t">
            <table className="w-full text-sm">
              <thead>
                <tr className="border-b text-left text-xs text-muted-foreground">
                  <th className="px-4 py-2 font-normal">{L("App::ShiftMatch")}</th>
                  <th className="px-4 py-2 font-normal">{L("App::GroupView:MatchWindow")}</th>
                </tr>
              </thead>
              <tbody>
                {match.map((candidate, index) => {
                  const window = candidateWindow(candidate);
                  const name = shiftNames[candidate.shiftId] ?? candidate.shiftId;
                  return (
                    // 候选没有稳定标识，位置就是它的身份
                    <tr key={`candidate-${index}`} className="border-b last:border-b-0">
                      <td className="px-4 py-2">
                        <span className="inline-flex items-center gap-2">
                          <ShiftChip shiftId={candidate.shiftId} name={name} />
                          {name}
                        </span>
                      </td>
                      <td className="px-4 py-2 tabular-nums">
                        {window
                          ? `${formatClock(window.start, L("App::NextDay"))} ~ ${formatClock(window.end, L("App::NextDay"))}`
                          : ""}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        ) : (
          <Foot>{L("App::GroupView:MatchOff")}</Foot>
        )}
      </FormCard>

      <FormCard title={L("App::GroupSection:Thresholds")}>
        <Pairs>
          <Pair label={L("App::GroupView:LateAbsence")} value={ladderPair(lateLadder)} off={!lateLadder.on} />
          <Pair label={L("App::GroupView:EarlyAbsence")} value={ladderPair(earlyLadder)} off={!earlyLadder.on} />
          <Pair
            label={L("App::GroupView:MakeupDeadline")}
            value={makeupSet ? hoursText(L, values.makeupDeadlineHours) : L("App::GroupView:Unlimited")}
            off={!makeupSet}
          />
          <Pair
            label={L("App::GenerateIssues")}
            value={L(values.generateIssues ? "App::GroupView:IssuesOn" : "App::GroupView:IssuesOff")}
            off={!values.generateIssues}
          />
          <Pair
            label={L("App::GroupView:MonthlyCap")}
            value={
              Number.isNaN(values.monthlyOvertimeCapMinutes)
                ? L("App::GroupView:NotSet")
                : L("App::GroupView:Minutes", values.monthlyOvertimeCapMinutes)
            }
            off
            note={L("App::GroupView:NotUsedYet")}
          />
        </Pairs>
      </FormCard>

      <FormCard title={L("App::GroupView:Overtime")}>
        <div className="-mt-2">
          <StatusBadge status={overtime.kind === "off" ? "neutral" : "success"}>
            {L(overtime.kind === "off" ? "App::GroupView:OvertimeOff" : "App::OvertimeEnabled")}
          </StatusBadge>
        </div>
        {overtime.kind === "off" && <Foot>{L("App::GroupView:OvertimeOffLine")}</Foot>}
        {overtime.kind === "same" && (
          <>
            <Pairs>
              {fields.map((field) => (
                <Pair key={field.label} label={field.label} value={field.text(overtime.rule)} />
              ))}
            </Pairs>
            <Foot>
              {L("App::GroupView:OvertimeSameFoot")}
              {L("App::GroupView:OvertimeNotUsed")}
            </Foot>
          </>
        )}
        {overtime.kind === "differ" && (
          <>
            <div className="-mx-4 overflow-x-auto border-y">
              <table className="w-full text-sm">
                <thead>
                  <tr className="border-b text-left text-xs text-muted-foreground">
                    <th className="px-4 py-2" />
                    {values.overtimeRules.map((rule) => (
                      <th key={rule.category} className="px-4 py-2 font-normal">
                        {L(OVERTIME_CATEGORY_KEYS[Number(rule.category)] ?? "")}
                      </th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {fields.map((field) => (
                    <tr key={field.label} className="border-b last:border-b-0">
                      <td className="px-4 py-2 text-muted-foreground">{field.label}</td>
                      {values.overtimeRules.map((rule) => (
                        <td key={rule.category} className="px-4 py-2 tabular-nums">
                          {field.text(rule)}
                        </td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Foot>{L("App::GroupView:OvertimeNotUsed")}</Foot>
          </>
        )}
      </FormCard>
    </>
  );
}
