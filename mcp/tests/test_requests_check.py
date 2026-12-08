import pytest

from hrc_mcp.requests_check import annotation, describe_adjustment, fragmented_only


def _applied(raw: int, effective: int, adjustment, *, kind: int = 0, leave_type: int | None = 2) -> dict:
    return {"kind": kind, "leaveType": leave_type, "rawMinutes": raw, "effectiveMinutes": effective, "adjustment": adjustment}


def _adj(*reasons: int, minimum=None, rounding=None, mode=None, chain=None, start=None, end=None) -> dict:
    return {"reasons": list(reasons), "minimumMinutes": minimum, "roundingMinutes": rounding, "roundingMode": mode, "chainMinutes": chain,
            "startLocal": start, "endLocal": end}


# 每种原因各一条：取整的步长与方向、起步时长、受限后计入的分钟、相连合算的整串与补足、零碎时段
@pytest.mark.parametrize("applied, kind, facts", [
    (_applied(65, 90, _adj(0, rounding=30, mode=0)), "事假", ("30 分钟", "向上")),
    (_applied(65, 60, _adj(0, rounding=30, mode=2)), "事假", ("30 分钟", "向下")),
    (_applied(40, 30, _adj(0, rounding=30, mode=1)), "事假", ("30 分钟", "四舍五入")),
    (_applied(30, 60, _adj(1, minimum=60)), "外出", ("外出", "起步 1 小时")),
    (_applied(30, 45, _adj(1, 2, minimum=60)), "事假", ("起步 1 小时", "0.75 小时")),
    (_applied(30, 40, _adj(5, minimum=60, chain=50)), "事假", ("相连", "起步 1 小时", "50 分", "10 分")),
    (_applied(67, 67, _adj(6, start="16:50", end="18:00")), "事假", ("16:50–18:00", "按实际")),
    (_applied(59, 60, _adj(6, 1, minimum=60, start="09:00", end="09:59")), "事假", ("09:00–09:59", "起步 1 小时")),
    (_applied(120, 250, {**_adj(7), "minimumHalfDays": 1}), "病假", ("病假按天计", "0.5 天")),
    (_applied(120, 480, {**_adj(7), "minimumHalfDays": 2}), "病假", ("起步 1 天", "全天")),
    (_applied(108, 120, _adj(8)), "事假", ("企微",)),
    (_applied(30, 60, _adj(3)), "出差", ("没有配置口径",)),
    (_applied(30, 60, _adj(4)), "事假", ("推不出原因",)),
])
def test_describe_adjustment_names_each_reason(applied, kind, facts):
    text = describe_adjustment(applied, kind)
    assert all(f in text for f in facts), text


def test_unadjusted_request_has_no_reason():
    assert describe_adjustment(_applied(60, 60, None), "事假") is None


def test_fragmented_only_is_decided_from_the_reason_list():
    assert fragmented_only(_adj(6)) is True
    assert fragmented_only(_adj(6, 1, minimum=60)) is False
    assert fragmented_only({"reasons": ["FragmentedTime"]}) is True


def test_annotation_uses_its_own_sentence_only_when_fragmented_is_the_only_reason():
    reason = describe_adjustment(_applied(67, 67, _adj(6, start="16:50", end="18:00")), "事假")
    alone = annotation(67, 67, reason, "9/1", True)
    assert "16:50–18:00" in alone and "1.12 小时" in alone and "9/1" in alone
    reason = describe_adjustment(_applied(59, 60, _adj(6, 1, minimum=60, start="09:00", end="09:59")), "事假")
    combined = annotation(60, 59, reason)
    assert "系统按 1 小时" in combined and "0.98 小时" in combined
