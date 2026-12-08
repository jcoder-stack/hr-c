import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useId, useMemo, useState } from "react";
import { useGetApiAttendancePeriodsCodeEmployeesEmployeeId } from "@/api/endpoints/period-summary/period-summary";
import {
	useDeleteApiAttendanceScheduleOverrides,
	usePostApiAttendanceScheduleOverridesBatch,
	usePostApiAttendanceScheduleOverridesSwap,
} from "@/api/endpoints/schedule-override/schedule-override";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import { postApiAttendanceScheduleOverridesSwapBodyReasonMax } from "@/api/schemas/schedule-override/schedule-override";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { dayOfWeek, toDateInput } from "@/components/attendance/time";
import {
	formatIso,
	ISO_DATE,
	parseIso,
} from "@/components/date-picker/date-io";
import { DatePicker } from "@/components/date-picker/date-picker";
import { Button } from "@/components/ui/button";
import {
	Dialog,
	DialogContent,
	DialogDescription,
	DialogFooter,
	DialogHeader,
	DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import {
	Select,
	SelectContent,
	SelectItem,
	SelectTrigger,
	SelectValue,
} from "@/components/ui/select";
import { Textarea } from "@/components/ui/textarea";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { WEEKDAY_KEYS } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import {
	type DayChoice,
	DECIDED_BY_EMPLOYEE_OVERRIDE,
	dayScheduleWrite,
	swapDates,
	swapNotOpposite,
} from "@/routes/_layout/_authed/periods/$code/-day-schedule";
import { shiftOptionLabel } from "@/routes/_layout/_authed/periods/$code/-punch-shifts";
import { FOLLOW_GROUP } from "@/routes/_layout/_authed/periods/$code/-schedule-anomalies";
import {
	DAY_KIND_KEYS,
	OVERRIDE_SCOPE_EMPLOYEE,
} from "@/routes/_layout/_authed/schedules/-roster";

/** 与 lookups 的下拉同一组参数，命中同一份缓存。 */
const ALL_SHIFTS = { MaxResultCount: 1000 };

/**
 * 单日「改排班」：任何一天都能改成某个班次、休息、调休（算出勤），撤回人改过的排班，或与另一天调班。
 * 调班一次写两天（后端同一事务），哪天上班由这天原本上不上班决定，见 {@link swapDates}。
 */
export function DayScheduleDialog(props: {
	code: string;
	employeeId: string;
	employeeName?: string | null;
	day: DayDto | null;
	onOpenChange: (open: boolean) => void;
	onScheduled: (employeeIds: string[], dates: string[]) => void | Promise<void>;
}) {
	return (
		<Dialog open={props.day !== null} onOpenChange={props.onOpenChange}>
			<DialogContent className="sm:max-w-lg">
				{props.day ? (
					<DayScheduleForm key={props.day.date} {...props} day={props.day} />
				) : null}
			</DialogContent>
		</Dialog>
	);
}

function DayScheduleForm(props: {
	code: string;
	employeeId: string;
	employeeName?: string | null;
	day: DayDto;
	onOpenChange: (open: boolean) => void;
	onScheduled: (employeeIds: string[], dates: string[]) => void | Promise<void>;
}) {
	const L = useLocalization();
	const showBackendError = useBackendErrorToast();
	const reasonId = useId();
	const otherId = useId();
	const shifts = useGetApiAttendanceShifts(ALL_SHIFTS).data?.items;
	const batch = usePostApiAttendanceScheduleOverridesBatch();
	const swap = usePostApiAttendanceScheduleOverridesSwap();
	const clear = useDeleteApiAttendanceScheduleOverrides();
	// 与个人页同一个查询，命中缓存：用来看对调那天现在排的是什么
	const periodDays = useGetApiAttendancePeriodsCodeEmployeesEmployeeId(
		props.code,
		props.employeeId,
	).data?.days;
	const date = toDateInput(props.day.date);
	const [choice, setChoice] = useState<DayChoice>("work");
	const [shift, setShift] = useState(FOLLOW_GROUP);
	const [otherDate, setOtherDate] = useState("");
	const [reason, setReason] = useState("");
	const [reasonInvalid, setReasonInvalid] = useState(false);
	const [submitting, setSubmitting] = useState(false);

	const nightLabel = L("App::LegendNightShift");
	const shiftById = useMemo(
		() => new Map((shifts ?? []).map((item) => [item.id ?? "", item])),
		[shifts],
	);
	const shiftLabel = (id: string) => {
		if (id === FOLLOW_GROUP) return L("App::OffSchedule:FollowGroup");
		const found = shiftById.get(id);
		return found ? shiftOptionLabel(found, nightLabel) : id;
	};
	const dayLabel = (value: string) =>
		`${value} ${L(WEEKDAY_KEYS[dayOfWeek(value)])}`;
	const current =
		props.day.shiftName ||
		L(DAY_KIND_KEYS[props.day.kind ?? 0] ?? "App::DayKind:RestDay");
	const overridden = props.day.decidedBy === DECIDED_BY_EMPLOYEE_OVERRIDE;
	const otherDay = periodDays?.find(
		(item) => toDateInput(item.date) === otherDate,
	);
	const otherCurrent = otherDay
		? otherDay.shiftName ||
			L(DAY_KIND_KEYS[otherDay.kind ?? 0] ?? "App::DayKind:RestDay")
		: null;
	const notOpposite =
		otherDate !== date && swapNotOpposite(props.day.kind, otherDay?.kind);
	const write = dayScheduleWrite({
		employeeId: props.employeeId,
		date,
		dayKind: props.day.kind,
		choice,
		shift,
		otherDate,
		otherDayKind: otherDay?.kind,
		reason,
	});
	const swapPair =
		choice === "swap" && otherDate !== "" && otherDate !== date
			? swapDates(date, props.day.kind, otherDate)
			: null;

	const submit = async () => {
		if (!write) return;
		if (write.kind !== "clear" && reason.trim() === "") {
			setReasonInvalid(true);
			return;
		}
		setSubmitting(true);
		try {
			if (write.kind === "batch") await batch.mutateAsync({ data: write.body });
			else if (write.kind === "swap")
				await swap.mutateAsync({ data: write.body });
			else
				await clear.mutateAsync({
					params: {
						scope: OVERRIDE_SCOPE_EMPLOYEE,
						targetId: write.employeeId,
						from: write.date,
						to: write.date,
					},
				});
		} catch (error) {
			showBackendError(error);
			return;
		} finally {
			setSubmitting(false);
		}
		props.onOpenChange(false);
		await props.onScheduled([props.employeeId], write.dates);
	};

	const shiftSelect = (label: string) => (
		<div className="space-y-2">
			<Label>{label}</Label>
			<Select value={shift} onValueChange={setShift}>
				<SelectTrigger className="w-full">
					<SelectValue>{shiftLabel(shift)}</SelectValue>
				</SelectTrigger>
				<SelectContent>
					<SelectItem value={FOLLOW_GROUP}>
						{L("App::OffSchedule:FollowGroup")}
					</SelectItem>
					{(shifts ?? []).map((item) =>
						item.id ? (
							<SelectItem key={item.id} value={item.id}>
								{shiftOptionLabel(item, nightLabel)}
							</SelectItem>
						) : null,
					)}
				</SelectContent>
			</Select>
		</div>
	);

	return (
		<>
			<DialogHeader>
				<DialogTitle>{L("App::DaySchedule:Title", dayLabel(date))}</DialogTitle>
				<DialogDescription>
					{[props.employeeName, L("App::DaySchedule:Current", current)]
						.filter(Boolean)
						.join(" · ")}
				</DialogDescription>
			</DialogHeader>

			<div className="space-y-4">
				<ToggleGroup
					type="single"
					variant="outline"
					value={choice}
					onValueChange={(value) =>
						value ? setChoice(value as DayChoice) : undefined
					}
					className="flex w-full flex-wrap"
				>
					<ToggleGroupItem value="work">
						{L("App::DaySchedule:Work")}
					</ToggleGroupItem>
					<ToggleGroupItem value="rest">
						{L("App::DayKind:RestDay")}
					</ToggleGroupItem>
					<ToggleGroupItem value="paidRest">
						{L("App::DayKind:PaidRestDay")}
					</ToggleGroupItem>
					<ToggleGroupItem value="swap">
						{L("App::DaySchedule:Swap")}
					</ToggleGroupItem>
					{overridden ? (
						<ToggleGroupItem value="clear">
							{L("App::DaySchedule:Clear")}
						</ToggleGroupItem>
					) : null}
				</ToggleGroup>

				{choice === "work" ? shiftSelect(L("App::OffSchedule:Shift")) : null}

				{choice === "swap" ? (
					<>
						<div className="space-y-2">
							<Label htmlFor={otherId}>{L("App::DaySchedule:SwapWith")}</Label>
							<DatePicker
								id={otherId}
								value={parseIso(otherDate, ISO_DATE)}
								onChange={(value) => setOtherDate(formatIso(value, ISO_DATE))}
							/>
							<p
								className={
									notOpposite
										? "text-sm text-destructive"
										: "text-sm text-muted-foreground"
								}
							>
								{otherDate === date
									? L("App::DaySchedule:SwapSameDay")
									: notOpposite && otherCurrent
										? L(
												"App::DaySchedule:SwapNotOpposite",
												dayLabel(otherDate),
												otherCurrent,
											)
										: swapPair
											? L(
													"App::DaySchedule:SwapResult",
													dayLabel(swapPair.workDate),
													dayLabel(swapPair.restDate),
												)
											: L("App::DaySchedule:SwapHint")}
							</p>
						</div>
						{shiftSelect(L("App::DaySchedule:SwapShift"))}
					</>
				) : null}

				{choice === "clear" ? (
					<p className="text-sm text-muted-foreground">
						{L("App::DaySchedule:ClearHint")}
					</p>
				) : (
					<div className="space-y-2">
						<Label htmlFor={reasonId}>{L("App::OffSchedule:Reason")}</Label>
						<Textarea
							id={reasonId}
							value={reason}
							maxLength={postApiAttendanceScheduleOverridesSwapBodyReasonMax}
							placeholder={L("App::PersonSchedule:ReasonPlaceholder")}
							aria-invalid={reasonInvalid || undefined}
							onChange={(event) => {
								setReason(event.target.value);
								if (event.target.value.trim() !== "") setReasonInvalid(false);
							}}
						/>
						{reasonInvalid ? (
							<p className="text-sm text-destructive">
								{L("App::OffSchedule:ReasonRequired")}
							</p>
						) : null}
					</div>
				)}
			</div>

			<DialogFooter>
				<Button
					type="button"
					variant="outline"
					onClick={() => props.onOpenChange(false)}
				>
					{L("Form:Cancel")}
				</Button>
				<Button
					type="button"
					disabled={!write || submitting}
					onClick={() => void submit()}
				>
					{L("App::DaySchedule:Submit")}
				</Button>
			</DialogFooter>
		</>
	);
}
