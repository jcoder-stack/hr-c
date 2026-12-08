import pathlib

import pytest

from hrc_mcp.ui_guide import UiGuide, UiGuideError, section_category

GUIDE_DIR = pathlib.Path(__file__).parent / "ui-guide"


@pytest.fixture(scope="module")
def guide():
    return UiGuide.load(str(GUIDE_DIR))


def test_loads_pages_with_routes_meta_line_and_required_sections(guide):
    by_title = {p.title: p for p in guide.pages}
    assert set(by_title) == {"班次", "排班表"}
    shifts = by_title["班次"]
    assert shifts.route == "/shifts" and shifts.file == "shifts.md"
    # 第三行原样保留
    assert shifts.meta.startswith("路径：【配置】→【班次】") and "MCP：`shift_update`" in shifts.meta
    for page in guide.pages:
        assert set(page.sections) == {"用途", "字段", "操作", "常见任务"}
    assert [s.title for s in shifts.subsections["常见任务"]] == ["调整迟到或早退容忍", "配一个跨零点的夜班"]


def test_section_text_is_verbatim_starting_at_the_heading_line(guide):
    shifts = next(p for p in guide.pages if p.title == "班次")
    coding = shifts.subsections["字段"][0]
    assert coding.text.startswith("### 编码")
    assert "【班次编码已存在。】" in coding.text
    # 下一小节的标题不该被带进来
    assert "迟到容忍" not in coding.text.split("\n", 1)[1]


def test_purpose_first_sentence_stops_at_the_first_period(guide):
    shifts = next(p for p in guide.pages if p.title == "班次")
    sentence = shifts.purpose_first_sentence()
    assert sentence.endswith("。") and sentence.count("。") == 1
    assert "打卡窗口。" in sentence and "才会生效" not in sentence


def test_section_category_finds_the_parent_heading(guide):
    schedules = next(p for p in guide.pages if p.title == "排班表")
    task = schedules.subsections["常见任务"][0]
    assert section_category(schedules, task) == "常见任务"


def test_missing_directory_or_required_second_level_heading_refuses(tmp_path):
    with pytest.raises(UiGuideError):
        UiGuide.load(str(GUIDE_DIR / "nowhere"))
    (tmp_path / "broken.md").write_text(
        "# 坏页\n\n路径：【配置】→【坏页】（`/broken`）· 权限：`Attendance.Broken` · MCP：无\n\n## 用途\n\n没什么用途。\n\n## 字段\n\n没有字段。\n",
        encoding="utf-8",
    )
    with pytest.raises(UiGuideError):
        UiGuide.load(str(tmp_path))


def test_find_exact_page_or_task_title(guide):
    hits = guide.find("班次")
    assert len(hits) == 1 and hits[0][0].title == "班次" and hits[0][1] is None
    assert guide.find("不存在的东西") == []
    [(page, section)] = guide.find("让某人某天改上另一个班或改休息")
    assert page.title == "排班表" and section.text.startswith("### ") and "【设为休息】" in section.text


def test_find_by_page_title_substring_returns_only_the_page(guide):
    # 页面名包含命中单独短路：不该把「排班」这个字眼出现过的三级小节全部搭进来
    hits = guide.find("排班")
    assert hits == [(next(p for p in guide.pages if p.title == "排班表"), None)]


def test_find_by_substring_can_return_several_third_level_hits_when_no_page_title_matches(guide):
    hits = guide.find("改")
    assert len(hits) > 1
    assert all(section is not None for _, section in hits)
    assert ("排班表", "撤销某人某天的改班") in {(p.title, s.title) for p, s in hits}


_SETTINGS_PAGE = (
    "# 模块设置\n\n路径：【配置】→【模块设置】（`/settings`）· 权限：`Attendance.Settings` · MCP：无\n\n## 用途\n\n租户级口径。\n\n## 字段\n\n"
    "### 入职当天不判异常\n\n- 界面：【核算口径】→【入职日豁免】，开关；下方提示【改动后需重算周期才生效。】\n- 含义：入职当天不判\n\n"
    "### 迟到容忍 / 早退容忍\n\n- 界面：【迟到容忍（分钟）】【早退容忍（分钟）】，数字\n\n"
    "### 左上筛选\n\n- 界面：左上【部门】下拉\n\n### 人群\n\n- 界面：【人群来源】为【部门】时的【部门】，下拉\n\n## 操作\n\n### 保存\n\n点【保存】。\n\n## 常见任务\n\n### 打开入职日豁免\n\n1. 打开【入职日豁免】\n"
)


@pytest.fixture
def settings_guide(tmp_path):
    (tmp_path / "settings.md").write_text(_SETTINGS_PAGE, encoding="utf-8")
    return UiGuide.load(str(tmp_path))


def test_find_by_the_ui_label_on_the_interface_line(settings_guide):
    for topic in ("入职日豁免", "【入职日豁免】"):
        hits = settings_guide.find(topic)
        assert [(s.title if s else None) for _, s in hits] == ["入职当天不判异常"], topic
    # 并排的几个【】都是这一节的字段名；提示文字与正文里的【】不算
    assert [s.title for _, s in settings_guide.find("早退容忍（分钟）")] == ["迟到容忍 / 早退容忍"]
    # 开头的【】后面接着「为」「页」「对话框」这类字时，它是条件或所在位置，不是字段名
    for topic in ("改动后需重算周期才生效。", "部门", "人群来源"):
        assert settings_guide.find(topic) == [], topic
    # 包含匹配也认字段名
    assert {s.title for _, s in settings_guide.find("豁免")} == {"入职当天不判异常", "打开入职日豁免"}


def test_closest_pages_rank_by_shared_characters_and_cap_the_count(guide):
    assert [p.title for p in guide.closest("早退容忍规则", 3)] == ["班次"]
    assert len(guide.closest("班次排班", 1)) == 1 and guide.closest("ⓧⓨ", 3) == []
    # 「用途」「常见任务」每页都有；「早退规则」只沾一半（早、退），问句虚字不算
    assert guide.closest("用途任务", 3) == [] and guide.closest("早退规则", 3) == [] and guide.closest("早怎么样", 3) == []
