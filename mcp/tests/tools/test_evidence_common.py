import pytest

from hrc_mcp.tools.evidence_common import clock_range_text, offset_range_text, ratio_text


def _q(q1, q3, n, median=None):
    return {"q1": q1, "q3": q3, "n": n, "median": (q1 + q3) / 2 if median is None else median}


def test_offset_range_text():
    # 两头同号：从小到大给出两端；正负都有：给出早到与晚到两头；不说「一般」
    early = offset_range_text(_q(-18.4, -8.6, 22))
    assert "22 天" in early and "早到" in early and "9" in early and "18" in early
    assert "晚走" in offset_range_text(_q(70, 125, 8), early="早走", late="晚走")
    mixed = offset_range_text(_q(-11, 708, 24))
    assert "早到 11 分" in mixed and "晚到 11 小时 48 分" in mixed and "一般" not in mixed
    single = offset_range_text(_q(0, 0, 1))
    assert "1 天" in single and "准点" in single
    # 取整后两端相同就只说一个数
    assert offset_range_text(_q(12.2, 12.4, 6)).count("12") == 1


def test_clock_range_text():
    text = clock_range_text({"q1": "07:49", "q3": "19:48", "median": "13:46", "n": 24})
    assert "07:49" in text and "19:48" in text and "13:46" not in text and "一般" not in text
    assert clock_range_text({"q1": "07:52", "q3": "07:52", "median": "07:52", "n": 1}).count("07:52") == 1


@pytest.mark.parametrize("ratio, shown", [(74.05, "约 74 倍"), (1.52, "约 1.5 倍"), (5, "约 5 倍")])
def test_ratio_text_rounds_by_magnitude(ratio, shown):
    assert shown in ratio_text(ratio)
