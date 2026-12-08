import type {
	JcStackAttendanceScheduleBatchScheduleOverrideDto as BatchOverrideDto,
	JcStackAttendanceScheduleSwapScheduleDaysDto as SwapDto,
} from "@/api/models";
import { FOLLOW_GROUP } from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";
import {
	DAY_KIND,
	OVERRIDE_KIND,
	OVERRIDE_SCOPE_EMPLOYEE,
} from "@/routes/_layout/_authed/schedules/-roster";

/** 后端 ScheduleDecidedBy.EmployeeOverride：这天的排班是人按员工改过的，才有「恢复按规则」可撤。 */
export const DECIDED_BY_EMPLOYEE_OVERRIDE = 0;

export type DayChoice = "work" | "rest" | "paidRest" | "clear" | "swap";

export type DayScheduleWrite =
	| { kind: "batch"; body: BatchOverrideDto; dates: string[] }
	| { kind: "swap"; body: SwapDto; dates: string[] }
	| { kind: "clear"; employeeId: string; date: string; dates: string[] };

/**
 * 调班两天谁上班谁休息：这天原本上班，就是这天休息、对调的那天上班；原本不上班（休息、节假日、调休）则反过来。
 * HR 从哪一天点进来都一样，不必先想清楚该从上班日还是休息日开始。
 */
export function swapDates(
	date: string,
	dayKind: number | undefined,
	otherDate: string,
) {
	return dayKind === DAY_KIND.ScheduledWorkday
		? { workDate: otherDate, restDate: date }
		: { workDate: date, restDate: otherDate };
}

/**
 * 两天原本同为上班、或同为不上班时不能调班：写进去只是单改了一天。另一天不在本周期、看不到排班时为 false，交给后端判。
 */
export function swapNotOpposite(
	dayKind: number | undefined,
	otherKind: number | undefined,
) {
	if (otherKind === undefined) return false;
	return (
		(dayKind === DAY_KIND.ScheduledWorkday) ===
		(otherKind === DAY_KIND.ScheduledWorkday)
	);
}

/** 单日「改排班」要写的那一笔；还没选全（上班没选班次、调班没选另一天或选了同一天）或两天不成对时为 null。 */
export function dayScheduleWrite(input: {
	employeeId: string;
	date: string;
	dayKind: number | undefined;
	choice: DayChoice;
	shift: string;
	otherDate: string;
	/** 对调那天现在的排班；不在本周期时不传。 */
	otherDayKind?: number;
	reason: string;
}): DayScheduleWrite | null {
	const { employeeId, date, choice } = input;
	const shiftId =
		input.shift === FOLLOW_GROUP || input.shift === ""
			? undefined
			: input.shift;
	const reason = input.reason.trim() || undefined;
	if (choice === "clear")
		return { kind: "clear", employeeId, date, dates: [date] };
	if (choice === "swap") {
		if (
			input.otherDate === "" ||
			input.otherDate === date ||
			input.shift === ""
		)
			return null;
		if (swapNotOpposite(input.dayKind, input.otherDayKind)) return null;
		const { workDate, restDate } = swapDates(
			date,
			input.dayKind,
			input.otherDate,
		);
		return {
			kind: "swap",
			body: { employeeId, workDate, restDate, shiftId, reason },
			dates: [date, input.otherDate],
		};
	}
	if (choice === "work" && input.shift === "") return null;
	const kind =
		choice === "work"
			? OVERRIDE_KIND.ScheduledWorkday
			: choice === "rest"
				? OVERRIDE_KIND.RestDay
				: OVERRIDE_KIND.PaidRestDay;
	return {
		kind: "batch",
		body: {
			scope: OVERRIDE_SCOPE_EMPLOYEE,
			targetIds: [employeeId],
			from: date,
			to: date,
			kind,
			shiftId: choice === "work" ? shiftId : undefined,
			reason,
		},
		dates: [date],
	};
}
