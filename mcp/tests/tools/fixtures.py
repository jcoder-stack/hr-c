"""跨工具共享的周期视图夹具：一个弹性班、大小周考勤组的员工，2026-08 八天样例，覆盖 hrc_get_employee_period /
hrc_explain_day / hrc_classify_employee_issues 等工具讲法要用到的全部情形。日期顺序固定，后续测试按下标引用。"""

import calendar

import httpx

BASE = "http://host:8080"

SHIFT_NAME = "弹性 08:00-09:00 到"

EMPLOYEE = {
    "id": "e1",
    "name": "张三",
    "status": 0,
    "externalIds": [{"provider": 0, "value": "zhangsan"}],
    "departments": [{"departmentId": "d1", "path": ["公司", "生产部", "一线"]}],
}


def _punch(day: str, seq: int, at: str, *, source: int = 0, kind: int = 0, voided: bool = False, wecom_mark: int = 0, superseded: bool = False) -> dict:
    return {"id": f"pk-{day}-{seq}", "atLocal": f"2026-08-{day}T{at}:00", "source": source, "kind": kind,
            "voided": voided, "weComMark": wecom_mark, "superseded": superseded}


def _segment(day: str, *, planned=("08:00", "18:30"), expected=("08:00", "18:30"), check_in=None, check_out=None,
             arrival_delay=0, departure_advance=0, late=0, early=0, absent=0, late_folded=False, early_folded=False, flags=0) -> dict:
    def local(t):
        return None if t is None else f"2026-08-{day}T{t}:00"

    return {
        "index": 0,
        "plannedStartLocal": local(planned[0]), "plannedEndLocal": local(planned[1]),
        "expectedStartLocal": local(expected[0]), "expectedEndLocal": local(expected[1]),
        "checkInLocal": local(check_in), "checkOutLocal": local(check_out),
        "arrivalDelayMinutes": arrival_delay, "departureAdvanceMinutes": departure_advance,
        "lateMinutes": late, "earlyLeaveMinutes": early, "absentMinutes": absent,
        "lateFoldedIntoAbsence": late_folded, "earlyLeaveFoldedIntoAbsence": early_folded, "flags": flags,
    }


def _day(day: str, **overrides) -> dict:
    base = {
        "date": f"2026-08-{day}",
        "kind": 0,
        "shiftName": SHIFT_NAME,
        "calculated": True,
        "calculatedReason": 0,
        "segments": [],
        "totalWorkMinutes": 0,
        "lateMinutes": 0,
        "earlyLeaveMinutes": 0,
        "absentMinutes": 0,
        "leaveMinutes": 0,
        "outingMinutes": 0,
        "businessTripMinutes": 0,
        "issueFlags": 0,
        "warnings": [],
        "requests": [],
        "rawFigures": {},
        "correctionId": None,
        "corrections": [],
        "requestDetails": [],
        "punches": [],
    }
    base.update(overrides)
    return base


DAY_03 = _day(
    "03",
    segments=[_segment("03", planned=("08:00", "18:30"), expected=("08:20", "17:50"), check_in="08:20", check_out="17:55")],
    totalWorkMinutes=575,
    punches=[_punch("03", 1, "08:20"), _punch("03", 2, "17:55")],
)

DAY_04 = _day(
    "04",
    segments=[_segment("04", planned=("08:00", "18:30"), expected=("09:00", "18:30"), check_in="10:30", check_out="18:30",
                       arrival_delay=90, absent=90, late_folded=True, flags=16)],
    totalWorkMinutes=480,
    absentMinutes=90,
    issueFlags=16,
    warnings=["MakeupExpired"],
    punches=[_punch("04", 1, "10:30"), _punch("04", 2, "18:30")],
)

DAY_05 = _day(
    "05",
    segments=[
        {**_segment("05", planned=("08:00", "12:00"), expected=("08:00", "12:00"), check_in="08:00", check_out="12:00"), "index": 0},
        {**_segment("05", planned=("13:30", "17:30"), expected=("13:30", "17:30"), check_in="13:30", check_out=None, flags=8), "index": 1},
    ],
    totalWorkMinutes=470,
    issueFlags=8,
    punches=[_punch("05", 1, "08:00"), _punch("05", 2, "12:00"), _punch("05", 3, "13:30")],
)

DAY_06 = _day("06", kind=1, shiftName=None, calculated=False, calculatedReason=4)

DAY_07 = _day("07", calculated=False, calculatedReason=1)

DAY_10 = _day(
    "10",
    segments=[_segment("10", planned=("08:00", "18:30"), expected=("09:00", "18:30"), check_in=None, check_out=None,
                       absent=480, flags=28)],
    absentMinutes=480,
    issueFlags=28,
)

DAY_11 = _day(
    "11",
    segments=[_segment("11", planned=("08:00", "18:30"), expected=("18:30", "18:30"), check_in=None, check_out=None)],
    leaveMinutes=480,
    requests=["Leave/Sick 480min"],
    requestDetails=[{
        "kind": 0, "leaveType": 0, "status": 0, "dateFrom": "2026-08-11", "dateTo": "2026-08-11",
        "statedText": "病假一天", "reason": "感冒", "approvalComment": None, "manual": False,
    }],
)

DAY_12 = _day(
    "12",
    segments=[_segment("12", planned=("08:00", "18:30"), expected=("18:30", "18:30"), check_in=None, check_out=None)],
    correctionId="c1",
    rawFigures={"absentMinutes": 480, "issueFlags": 16},
    corrections=[{"kind": 3, "status": 0, "detail": "豁免当天判定", "reason": "系统故障"}],
)

VIEW = {
    "period": {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 0},
    "isSnapshot": False,
    "employment": {"hireDate": "2024-03-01", "leaveDate": None, "status": 0},
    "summary": {
        "employeeNo": "10086",
        "employeeName": "张三",
        "weComAccount": "zhangsan",
        "departmentName": "生产部/一线",
        "attendanceGroupName": "大小周考勤",
        "scheduledDays": 21,
        "calculatedDays": 20,
        "issueDays": 3,
        "totalWorkMinutes": 9600,
        "absentMinutes": 570,
        "absentDays": 1.19,
        "leaveMinutes": 480,
        "leaveDays": 1,
        "outingMinutes": 0,
        "outingDays": 0,
        "businessTripMinutes": 0,
        "businessTripDays": 0,
        "actualWorkDays": 18.5,
        "lateCount": 0,
        "lateMinutes": 0,
        "earlyLeaveCount": 0,
        "earlyLeaveMinutes": 0,
        "missingCheckInCount": 1,
        "missingCheckOutCount": 1,
        "overtimeMinutes": 600,
        "settlementMode": 0,
        "leaveByType": [{"leaveType": 0, "minutes": 480, "days": 1}],
        "isSnapshot": False,
    },
    "days": [DAY_03, DAY_04, DAY_05, DAY_06, DAY_07, DAY_10, DAY_11, DAY_12],
}


def mock_employee(mock_api) -> None:
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMPLOYEE], "totalCount": 1}))


def mock_period(mock_api, code: str = "2026-08", status: int | str = 0, **workbench) -> None:
    """GET /periods/{code}：结果类工具用它判断数字是否过时；默认是「没有过时原因」的未封账周期。再次调用同一编码会覆盖前一次登记。"""
    mock_api.get(f"/api/attendance/periods/{code}").mock(return_value=httpx.Response(200, json={"code": code, "status": status, **workbench}))
    # 个人月历顺带取这个人的配置问题，默认没有；要具体问题的用例同一路径再登记一次
    mock_api.get(f"/api/attendance/periods/{code}/setup-issues").mock(return_value=httpx.Response(200, json={"items": []}))


def _natural_month(code: str, status: int | str = 0) -> dict:
    year, month = int(code[:4]), int(code[5:7])
    return {"code": code, "dateFrom": f"{code}-01", "dateTo": f"{code}-{calendar.monthrange(year, month)[1]:02d}", "status": status}


def mock_period_for_date(mock_api, *periods: dict) -> None:
    """GET /periods（列表）：按 from/to 与各期起止求交返回。不传周期就是 2026 年的自然月周期；传了就只有这些。"""
    items = list(periods) or [_natural_month(f"2026-{m:02d}") for m in range(1, 13)]

    def respond(request: httpx.Request) -> httpx.Response:
        q = request.url.params
        lo, hi = q.get("from"), q.get("to")
        hit = [p for p in items if (hi is None or p["dateFrom"] <= hi) and (lo is None or p["dateTo"] >= lo)]
        return httpx.Response(200, json={"items": hit})

    mock_api.get("/api/attendance/periods").mock(side_effect=respond)
