import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { hasMissingPunch } from "@/components/attendance/missing-punch";
import { ISSUE_FLAG } from "@/routes/_layout/_authed/periods/-employee-days";

export type DayIssueKind =
  | "shiftMismatch"
  | "late"
  | "earlyLeave"
  | "missingCheckIn"
  | "missingCheckOut"
  | "absent";

export interface DayIssue {
  kind: DayIssueKind;
  /** 对应的 IssueFlags 位，豁免这一项时就勾这一位。 */
  flag: number;
  minutes?: number;
  /** 这一项对着的应到或应走时刻；整天的结论（旷工、班次不符）没有。 */
  expectedLocal?: string;
  /** 实到或实走；缺卡没有。 */
  actualLocal?: string;
}

type Segment = NonNullable<DayDto["segments"]>[number];

const PER_SEGMENT: {
  kind: DayIssueKind;
  flag: number;
  hit: (segment: Segment) => boolean;
  minutes?: (segment: Segment) => number | undefined;
  expected: (segment: Segment) => string | undefined;
  actual?: (segment: Segment) => string | null | undefined;
  dayMinutes?: (day: DayDto) => number | undefined;
}[] = [
  {
    kind: "late",
    flag: ISSUE_FLAG.Late,
    hit: (segment) => (segment.lateMinutes ?? 0) > 0,
    minutes: (segment) => segment.lateMinutes,
    expected: (segment) => segment.expectedStartLocal,
    actual: (segment) => segment.checkInLocal,
    dayMinutes: (day) => day.lateMinutes,
  },
  {
    kind: "earlyLeave",
    flag: ISSUE_FLAG.EarlyLeave,
    hit: (segment) => (segment.earlyLeaveMinutes ?? 0) > 0,
    minutes: (segment) => segment.earlyLeaveMinutes,
    expected: (segment) => segment.expectedEndLocal,
    actual: (segment) => segment.checkOutLocal,
    dayMinutes: (day) => day.earlyLeaveMinutes,
  },
  {
    kind: "missingCheckIn",
    flag: ISSUE_FLAG.MissingCheckIn,
    hit: (segment) => ((segment.flags ?? 0) & ISSUE_FLAG.MissingCheckIn) !== 0,
    expected: (segment) => segment.expectedStartLocal,
  },
  {
    kind: "missingCheckOut",
    flag: ISSUE_FLAG.MissingCheckOut,
    hit: (segment) => ((segment.flags ?? 0) & ISSUE_FLAG.MissingCheckOut) !== 0,
    expected: (segment) => segment.expectedEndLocal,
  },
];

/**
 * 这天要处理的异常，一项一条：同一天迟到又缺卡时各有各的动作，并成一句就只能给一个。
 *
 * 列不列由整天的标志位说了算，段上的数字只用来指出是哪一段——豁免过的判定标志位已清，
 * 段上的分钟数却还在，照段去列会把已经处理掉的再摆出来。
 * 班次与打卡不符的天其余判定都挂起、不计数，只列这一项。
 */
export function dayIssues(day: DayDto): DayIssue[] {
  const flags = day.issueFlags ?? 0;
  if ((flags & ISSUE_FLAG.ShiftMismatch) !== 0) {
    return [{ kind: "shiftMismatch", flag: ISSUE_FLAG.ShiftMismatch }];
  }
  const segments = [...(day.segments ?? [])].sort((a, b) => (a.index ?? 0) - (b.index ?? 0));
  const issues: DayIssue[] = [];
  for (const rule of PER_SEGMENT) {
    if ((flags & rule.flag) === 0) continue;
    const hits = segments.filter(rule.hit);
    if (hits.length === 0) {
      issues.push({ kind: rule.kind, flag: rule.flag, minutes: rule.dayMinutes?.(day) });
      continue;
    }
    for (const segment of hits) {
      issues.push({
        kind: rule.kind,
        flag: rule.flag,
        minutes: rule.minutes?.(segment),
        expectedLocal: rule.expected(segment),
        actualLocal: rule.actual?.(segment) ?? undefined,
      });
    }
  }
  if ((flags & ISSUE_FLAG.Absent) !== 0) {
    issues.push({ kind: "absent", flag: ISSUE_FLAG.Absent, minutes: day.absentMinutes });
  }
  return issues;
}

export type WorkFigureState = "counted" | "countedDespiteMissing" | "unknown";

/**
 * 缺卡日的工时怎么摆。缺卡不等于没算工时：多段班首末卡都在时，考勤组可以设成中间缺的卡照算，
 * 后端给出的就是算好的数；只有后端也没算出来时才写「缺卡未计」。看后端的数，不在前端读那个开关。
 */
export function workFigureState(day: DayDto): WorkFigureState {
  if (!hasMissingPunch(day)) return "counted";
  return (day.totalWorkMinutes ?? 0) > 0 ? "countedDespiteMissing" : "unknown";
}
