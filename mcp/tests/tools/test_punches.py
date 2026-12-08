import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import punches
from .fixtures import BASE, VIEW, _day, _punch, mock_employee, mock_period_for_date
from ..schema_check import assert_matches_output_schema

AUG_PERIOD = {"code": "2026-08", "dateFrom": "2026-07-26", "dateTo": "2026-08-25", "status": 0}
NEXT_PERIOD = {"code": "2026-09", "dateFrom": "2026-08-26", "dateTo": "2026-09-25", "status": 0}


@pytest.fixture(autouse=True)
def _periods(mock_api):
    mock_period_for_date(mock_api)
    mock_employee(mock_api)


def _view(*days, code="2026-08"):
    return {**VIEW, "period": {**VIEW["period"], "code": code}, "days": list(days)}


def _wire(mock_api, view, code="2026-08"):
    return mock_api.get(f"/api/attendance/periods/{code}/employees/e1").mock(return_value=httpx.Response(200, json=view))


async def _run(**args):
    return await punches.run(HrcApi(BASE), "tok", {"employee": "zhangsan", **args})


async def test_punches_are_listed_chronologically_with_source_and_marks(mock_api):
    _wire(mock_api, _view(
        _day("04", punches=[_punch("04", 2, "18:30"), _punch("04", 1, "08:50", source=1)]),
        _day("03", punches=[
            _punch("03", 2, "17:55", voided=True),
            _punch("03", 1, "08:20", superseded=True),
            _punch("03", 3, "18:00", source=2, wecom_mark=2),
            _punch("03", 4, "12:00", wecom_mark=1),
        ]),
    ))

    out = await _run(period="2026-08")

    assert out.is_error is False
    s = out.structured
    assert s["outcome"] == "ok" and s["counts"] == {"total": 6, "voided": 1, "makeup": 1, "calibrated": 1}
    assert [(p["at"][5:16], p["source"], p["voided"], p["superseded"], p["wecomMark"]) for p in s["punches"]] == [
        ("08-03T08:20", "企微", False, True, None),
        ("08-03T12:00", "企微", False, False, "失效"),
        ("08-03T17:55", "企微", True, False, None),
        ("08-03T18:00", "HR 补录", False, False, "管理员校准"),
        ("08-04T08:50", "补卡生成", False, False, None),
        ("08-04T18:30", "企微", False, False, None),
    ]
    assert_matches_output_schema(punches.SPEC, out)


async def test_overnight_punch_belongs_to_previous_day(mock_api):
    night = _day("03", punches=[
        _punch("03", 1, "20:00"),
        {**_punch("03", 2, "02:10"), "atLocal": "2026-08-04T02:10:00"},
    ])
    _wire(mock_api, _view(night))

    out = await _run(period="2026-08")

    assert [(p["at"][5:16], p["belongsTo"][:10]) for p in out.structured["punches"]] == [("08-03T20:00", "2026-08-03"), ("08-04T02:10", "2026-08-03")]


async def test_card_listed_under_two_adjacent_days_is_counted_once(mock_api):
    shared = {**_punch("03", 9, "02:10"), "atLocal": "2026-08-04T02:10:00"}
    _wire(mock_api, _view(_day("03", punches=[shared]), _day("04", punches=[dict(shared)])))

    out = await _run(period="2026-08")

    assert out.structured["counts"]["total"] == 1 and len(out.structured["punches"]) == 1


async def test_range_is_cut_to_the_requested_days_across_periods(mock_api):
    mock_period_for_date(mock_api, AUG_PERIOD, NEXT_PERIOD)
    r1 = _wire(mock_api, _view(_day("24", punches=[_punch("24", 1, "08:10")]), _day("25", punches=[_punch("25", 1, "08:00")]), code="2026-08"))
    r2 = _wire(mock_api, _view(_day("26", punches=[_punch("26", 1, "08:05")]), code="2026-09"), code="2026-09")

    out = await _run(date_from="2026-08-25", date_to="2026-08-26")

    assert r1.called and r2.called
    assert [p["at"][:10] for p in out.structured["punches"]] == ["2026-08-25", "2026-08-26"]


async def test_bad_argument_combinations_are_rejected(mock_api):
    for args in ({}, {"period": "2026-08", "date_from": "2026-08-01", "date_to": "2026-08-02"},
                 {"date_from": "2026-08-01"}, {"date_from": "2026-08-05", "date_to": "2026-08-01"},
                 {"date_from": "08-01", "date_to": "08-02"}):
        out = await _run(**args)
        assert out.is_error is True and out.structured["outcome"] == "bad_input", args


async def test_no_punches_is_said_plainly(mock_api):
    _wire(mock_api, _view(_day("03")))

    out = await _run(period="2026-08")

    assert out.structured["counts"]["total"] == 0
    assert "窗口外的卡不归属任何排班日" in out.text and "窗口外的卡不归属任何排班日" in punches.DESCRIPTION


async def test_unknown_period_or_person_stops(mock_api):
    mock_api.get("/api/attendance/periods/2026-07/employees/e1").mock(return_value=httpx.Response(404, json={}))
    assert (await _run(period="2026-07")).structured["outcome"] == "not_found"

    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    out = await _run(period="2026-08")
    assert out.is_error is True and "没有找到" in out.text
