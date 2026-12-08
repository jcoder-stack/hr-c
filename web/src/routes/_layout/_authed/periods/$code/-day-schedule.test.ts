import { describe, expect, it } from "vitest";
import { dayScheduleWrite } from "@/routes/_layout/_authed/periods/$code/-day-schedule";
import { FOLLOW_GROUP } from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";
import {
	DAY_KIND,
	OVERRIDE_KIND,
} from "@/routes/_layout/_authed/schedules/-roster";

const base = {
	employeeId: "e1",
	date: "2026-11-08",
	shift: FOLLOW_GROUP,
	otherDate: "",
	reason: "调班",
};

describe("dayScheduleWrite", () => {
	it.each([
		// 原本上班的周日点调班：周日休息，对调的周六上班
		[
			DAY_KIND.ScheduledWorkday,
			{ workDate: "2026-11-07", restDate: "2026-11-08" },
		],
		// 原本休息的一天点调班：这天上班，对调的那天休息
		[DAY_KIND.RestDay, { workDate: "2026-11-08", restDate: "2026-11-07" }],
		[
			DAY_KIND.PublicHoliday,
			{ workDate: "2026-11-08", restDate: "2026-11-07" },
		],
	])("调班按这天原本上不上班决定哪天上班 (kind %s)", (dayKind, expected) => {
		const write = dayScheduleWrite({
			...base,
			dayKind,
			choice: "swap",
			otherDate: "2026-11-07",
		});
		expect(write?.kind).toBe("swap");
		expect(write?.kind === "swap" && write.body).toMatchObject({
			...expected,
			shiftId: undefined,
		});
		expect(write?.dates).toEqual(["2026-11-08", "2026-11-07"]);
	});

	it.each([
		["swap", "", FOLLOW_GROUP],
		["swap", "2026-11-08", FOLLOW_GROUP],
		["work", "", ""],
	] as const)(
		"没选全不写 (%s, other=%s, shift=%s)",
		(choice, otherDate, shift) => {
			expect(
				dayScheduleWrite({
					...base,
					dayKind: DAY_KIND.RestDay,
					choice,
					otherDate,
					shift,
				}),
			).toBeNull();
		},
	);

	it.each([
		["work", "s1", OVERRIDE_KIND.ScheduledWorkday, "s1"],
		["work", FOLLOW_GROUP, OVERRIDE_KIND.ScheduledWorkday, undefined],
		["rest", "s1", OVERRIDE_KIND.RestDay, undefined],
		["paidRest", "s1", OVERRIDE_KIND.PaidRestDay, undefined],
	] as const)("单天改成 %s 只写这一天", (choice, shift, kind, shiftId) => {
		const write = dayScheduleWrite({
			...base,
			dayKind: DAY_KIND.ScheduledWorkday,
			choice,
			shift,
		});
		expect(write?.kind === "batch" && write.body).toMatchObject({
			from: base.date,
			to: base.date,
			kind,
			shiftId,
		});
	});
});

describe("调班要一天上班一天不上班", () => {
	it.each([
		// 两天都上班、都不上班不成对；另一天不在本周期看不到排班时放行给后端判
		[DAY_KIND.ScheduledWorkday, DAY_KIND.ScheduledWorkday, false],
		[DAY_KIND.RestDay, DAY_KIND.PublicHoliday, false],
		[DAY_KIND.ScheduledWorkday, DAY_KIND.RestDay, true],
		[DAY_KIND.ScheduledWorkday, undefined, true],
	])("%s ↔ %s 能否写入", (dayKind, otherDayKind, writes) => {
		const write = dayScheduleWrite({
			...base,
			dayKind,
			otherDayKind,
			choice: "swap",
			otherDate: "2026-12-01",
		});
		expect(write !== null).toBe(writes);
	});
});
