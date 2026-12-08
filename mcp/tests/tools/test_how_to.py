import pathlib

import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import how_to
from hrc_mcp.ui_guide import UiGuide

BASE = "http://host:8080"
GUIDE_DIR = pathlib.Path(__file__).parent.parent / "ui-guide"


@pytest.fixture(autouse=True)
def guide():
    how_to.GUIDE = UiGuide.load(str(GUIDE_DIR))
    yield how_to.GUIDE
    how_to.GUIDE = None


async def test_no_topic_returns_the_index():
    out = await how_to.run(HrcApi(BASE), "tok", {})

    assert out.is_error is False
    assert out.structured["outcome"] == "index"
    assert len(out.structured["index"]) == 2


async def test_page_hit_returns_purpose_and_task_list():
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "班次"})

    assert out.is_error is False
    assert out.structured["outcome"] == "page"
    assert "调整迟到或早退容忍" in out.text


async def test_section_hit_returns_verbatim_text_and_source():
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "让某人某天改上另一个班或改休息"})

    assert out.is_error is False
    assert out.structured["outcome"] == "section"
    assert "来源：mcp/knowledge/ui-guide/schedules.md" in out.text
    assert out.structured["text"].startswith("### ")


async def test_multiple_hits_lists_choices_without_being_an_error():
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "改"})

    assert out.is_error is False
    assert out.structured["outcome"] == "multiple"
    assert len(out.structured["matches"]) > 1


async def test_no_hit_says_so_plainly_and_suggests_close_pages_instead_of_the_index():
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "早退容忍规则"})

    assert out.is_error is False
    assert out.structured["outcome"] == "none" and out.structured["index"] is None
    assert [p["title"] for p in out.structured["suggestions"]] == ["班次"] and "【排班表】" not in out.text
    assert "不带 topic" in out.text.split("④")[1]


REAL_GUIDE = pathlib.Path(__file__).resolve().parents[2] / "knowledge" / "ui-guide"


@pytest.fixture
def real_guide():
    if not REAL_GUIDE.is_dir():
        pytest.skip("缺 mcp/knowledge/ui-guide")
    how_to.GUIDE = UiGuide.load(str(REAL_GUIDE))
    return how_to.GUIDE


@pytest.mark.parametrize("topic, section", [
    ("入职日豁免", "入职当天不判异常"),
    ("【上月补卡的核算截止（次月前 N 天内提交才计入）】", "上月补卡的核算截止（次月前 N 天内提交才计入）"),
])
async def test_ui_field_names_hit_their_section_in_the_real_guide(real_guide, topic, section):
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": topic})

    assert out.structured["outcome"] == "section", out.text
    assert out.structured["matches"] == [{"page": "模块设置", "file": "attendance-settings.md", "section": section, "level": 3}]


async def test_a_miss_in_the_real_guide_suggests_at_most_three_pages_not_the_whole_index(real_guide):
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "迟到容忍怎么改"})

    assert out.structured["outcome"] == "none" and out.structured["index"] is None
    assert 1 <= len(out.structured["suggestions"]) <= 3 and out.structured["suggestions"][0]["title"] == "班次"
    shown = [p.title for p in real_guide.pages if f"【{p.title}】（" in out.text]
    assert len(shown) == len(out.structured["suggestions"]) < len(real_guide.pages)


@pytest.mark.parametrize("topic", ["社保", "工资条怎么发"])
async def test_an_unrelated_topic_in_the_real_guide_gets_no_suggestions(real_guide, topic):
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": topic})

    assert out.structured["outcome"] == "none" and out.structured["suggestions"] == []
    assert "不带 topic" in out.text.split("④")[1]
