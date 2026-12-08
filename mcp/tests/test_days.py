from datetime import datetime, timezone

from hrc_mcp import days


def test_flags_accepts_int_names_and_comma_joined():
    assert days.flags(17) == ["迟到", "旷工"]
    assert days.flags("Late, Absent") == ["迟到", "旷工"]
    assert days.flags("MissingCheckOut") == ["缺下班卡"]
    assert days.flags(0) == [] and days.flags(None) == [] and days.flags("None") == []
    assert days.has("Late, Absent", "Absent") and not days.has(4, "Absent")


def test_clock_takes_the_local_substring_without_tz_conversion():
    # 后端给 *Local 字段结尾拼了个多余的 Z，其实早已是上海挂钟时间；转时区会把时间错移 8 小时
    assert days.clock("2026-08-22T09:00:00Z") == "09:00"
    assert days.clock(None) is None


def test_segment_lines_use_expected_and_never_infer_folding():
    folded = {"segments": [{"index": 0, "plannedStartLocal": "2026-08-31T08:00:00", "plannedEndLocal": "2026-08-31T18:30:00",
                            "expectedStartLocal": "2026-08-31T09:00:00", "expectedEndLocal": "2026-08-31T18:30:00",
                            "checkInLocal": "2026-08-31T10:30:00", "checkOutLocal": "2026-08-31T18:40:00",
                            "arrivalDelayMinutes": 90, "departureAdvanceMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0, "absentMinutes": 90,
                            "lateFoldedIntoAbsence": True, "earlyLeaveFoldedIntoAbsence": False, "flags": 16}]}
    line = days.segment_lines(folded)[0]
    assert "应到 09:00" in line and "已整段折算为旷工" in line and "旷工 1 小时 30 分" in line

    not_folded = {"segments": [{**folded["segments"][0], "lateFoldedIntoAbsence": False, "absentMinutes": 240}]}
    line = days.segment_lines(not_folded)[0]
    assert "折算" not in line and "旷工 4 小时" in line

    covered = {"segments": [{**folded["segments"][0], "expectedStartLocal": "2026-08-31T18:30:00", "arrivalDelayMinutes": 0, "absentMinutes": 0, "lateFoldedIntoAbsence": False, "flags": 0}]}
    [line] = days.segment_lines(covered)
    assert "无出勤要求" in line

    missing = {"segments": [{**folded["segments"][0], "checkOutLocal": None, "arrivalDelayMinutes": 0, "absentMinutes": 0, "lateFoldedIntoAbsence": False, "flags": 8}]}
    assert "→ 缺下班卡" in days.segment_lines(missing)[0]


def test_day_state_distinguishes_rest_uncalculated_and_calculated():
    assert days.day_state({"kind": 1, "calculated": False, "calculatedReason": 4}) == "休息日"
    assert days.day_state({"kind": "ScheduledWorkday", "calculated": False, "calculatedReason": "NotEnded"}) == "未到核算时点"
    assert days.day_state({"kind": 0, "calculated": True, "calculatedReason": 0}) == "已核算"


def test_makeup_deadline_never_prints_year_9999():
    now = datetime(2026, 9, 1, 10, 0, tzinfo=timezone.utc)
    kind, text = days.makeup_deadline("9999-12-31T23:59:59.9999999", now)
    assert kind == "none" and "9999" not in text and "未设补卡时限" in text
    kind, text = days.makeup_deadline("2026-09-02T10:30:00Z", now)
    assert kind == "open" and "09-02 18:30" in text and "还有 24 小时" in text
    kind, text = days.makeup_deadline("2026-08-30T10:30:00Z", now)
    assert kind == "expired" and "08-30 18:30" in text


def test_review_state_is_three_way_and_corrected_wins():
    active_confirm = {"kind": 4, "status": 0}
    active_fix = {"kind": 3, "status": 0}
    revoked_fix = {"kind": 3, "status": 1}

    assert days.review_state({}) is None
    assert days.review_state({"corrections": [{"kind": "Confirm", "status": "Revoked"}]}) is None
    assert days.review_state({"corrections": [active_confirm]}) == "confirmed"
    assert days.review_state({"corrections": [{"kind": "Confirm", "status": "Active"}]}) == "confirmed"
    assert days.review_state({"corrections": [active_confirm, active_fix]}) == "corrected"
    assert days.review_state({"corrections": [active_confirm, revoked_fix]}) == "confirmed"
    assert days.review_state({"correctionId": "c1", "corrections": [active_confirm]}) == "corrected"
    assert days.is_corrected({"corrections": [active_confirm]}) is False
    assert days.is_confirmed({"corrections": [active_confirm]}) is True


def test_shift_mismatch_is_an_issue_and_the_cell_says_so():
    day = {"issueFlags": 32, "calculated": True, "kind": 0, "lateMinutes": 0, "rawFigures": {"lateMinutes": 7, "issueFlags": 33}}
    assert days.day_severity(day) == "issue"
    assert days.cell_summary(day) == "班次不符"
    assert days.flags("ShiftMismatch") == ["班次与打卡不符"]


def test_confirm_schedule_alone_is_not_a_review():
    confirm_schedule = {"kind": "ConfirmSchedule", "status": "Active"}
    confirm = {"kind": "Confirm", "status": "Active"}
    assert days.review_state({"corrections": [confirm_schedule, confirm]}) == "confirmed"
    assert days.review_state({"corrections": [confirm_schedule]}) is None


def test_rest_day_overtime_and_missing_punch_with_work_show_hours():
    sunday = {"date": "2026-10-11", "kind": 1, "calculated": True, "overtimeMinutes": 480, "segments": []}
    assert days.cell_summary(sunday) == "周日加班 8 小时"
    holiday = {"date": "2026-10-01", "kind": 2, "calculated": True, "overtimeMinutes": 120, "segments": []}
    assert days.cell_summary(holiday) == "法定节假日加班 2 小时"
    missing = {"date": "2026-10-06", "kind": 0, "calculated": True, "issueFlags": 12, "totalWorkMinutes": 480,
               "segments": [{"index": 0, "flags": 12}]}
    assert days.cell_detail(missing) == "工时 8 小时 · 缺 2 张卡"
