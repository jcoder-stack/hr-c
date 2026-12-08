/** 排班页已经维护了一份 DayKind 码表，逐日页直接借用，不在这里抄第二份。 */
export { DAY_KIND_KEYS } from "@/routes/_layout/_authed/schedules/-roster";

/** 员工页已经维护了一份 EmployeeStatus 码表，同理借用。 */
export { EMPLOYEE_STATUS_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";

/** 照 src/api/models/jcStackAttendanceSettlementCalculatedReason.ts 的实际成员抄，
 *  对应后端 JcStack.Attendance.Settlement.CalculatedReason。 */
export const CALCULATED_REASON_KEYS: Record<number, string> = {
  0: "App::CalculatedReason:Calculated",
  1: "App::CalculatedReason:NotEnded",
  2: "App::CalculatedReason:Closed",
  3: "App::CalculatedReason:Failed",
  4: "App::CalculatedReason:NotCalculated",
  5: "App::CalculatedReason:NoPunchData",
};

/** 后端 AttendanceIssueFlags 的位值；生成的枚举模型只有 `NUMBER_16` 这种名字，认不出语义。 */
export const ISSUE_FLAG = {
  Late: 1,
  EarlyLeave: 2,
  MissingCheckIn: 4,
  MissingCheckOut: 8,
  Absent: 16,
  ShiftMismatch: 32,
} as const;

/** 一天可以同时迟到 + 缺下班卡。顺序按「先时间后缺卡再旷工」排，与 HR 看一天的顺序一致；
 *  班次与打卡不符是整天的结论（其余几项挂起），排最前。未知位一律忽略而不是造一个空词条键。 */
const ISSUE_FLAGS: [number, string][] = [
  [ISSUE_FLAG.ShiftMismatch, "App::IssueFlag:ShiftMismatch"],
  [ISSUE_FLAG.Late, "App::IssueFlag:Late"],
  [ISSUE_FLAG.EarlyLeave, "App::IssueFlag:EarlyLeave"],
  [ISSUE_FLAG.MissingCheckIn, "App::IssueFlag:MissingCheckIn"],
  [ISSUE_FLAG.MissingCheckOut, "App::IssueFlag:MissingCheckOut"],
  [ISSUE_FLAG.Absent, "App::IssueFlag:Absent"],
];

/** 位标志拆成词条键；无标志返回空数组。 */
export function issueFlagKeys(flags: number | null | undefined): string[] {
  if (!flags) return [];
  return ISSUE_FLAGS.filter(([bit]) => (flags & bit) !== 0).map(([, key]) => key);
}

/** 本周期内最后一次有效打卡的日期，没有有效打卡时返回空串。
 *  登记离职日期时拿它当默认值：HR 手上的判断依据就是「他最后一次刷卡是哪天」。 */
export function lastPunchDate(
  days: { date?: string; punches?: { voided?: boolean }[] | null }[],
): string {
  let latest = "";
  for (const day of days) {
    const date = day.date ?? "";
    if (!date || date <= latest) continue;
    if ((day.punches ?? []).some((punch) => !punch.voided)) latest = date;
  }
  return latest;
}

const SCHEDULED_WORKDAY = 0;

/** 本周期末尾那段连续旷工：从最后一个已核算的天往回数，遇到不旷工的工作日就停。
 *  休息日、节假日不上班，没核算的天还没有结论，都只跳过、不打断；末尾不是旷工时返回 null。
 *  只看末尾，是因为它回答的是「这个人现在还来不来」——月中旷了几天又回来上班的，不是这个问题。 */
export function trailingAbsenceRun(
  days: { date?: string; kind?: number; calculated?: boolean; absentMinutes?: number }[],
): { from: string; workdays: number } | null {
  const sorted = days.filter((day) => day.date).sort((a, b) => b.date!.localeCompare(a.date!));
  let from = "";
  let workdays = 0;
  for (const day of sorted) {
    if (!day.calculated) continue;
    if ((day.absentMinutes ?? 0) > 0) {
      from = day.date!;
      workdays += 1;
    } else if (day.kind === SCHEDULED_WORKDAY) {
      break;
    }
  }
  return workdays > 0 ? { from, workdays } : null;
}
