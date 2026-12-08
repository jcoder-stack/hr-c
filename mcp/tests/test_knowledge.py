import pathlib
import pytest

from hrc_mcp.knowledge import AnomalyCauses, KnowledgeBase, KnowledgeError, side, strip_codes


def test_loads_parser_module_and_yaml(knowledge_dir):
    kb = KnowledgeBase.load(knowledge_dir)
    assert [e["id"] for e in kb.entries] == ["R901", "R902", "R903", "R904"]
    assert kb.metric_names["ActualAttendanceDays"] == "实际出勤" and "DayStatus" in kb.metrics
    assert [e["id"] for e in kb.for_metric("LateMinutes")] == ["R902"] and kb.for_metric("OutingHours") == []
    # 次数与分钟共用条目
    assert [e["id"] for e in kb.for_metric("LateCount")] == ["R902"] and kb.metric_names["LateCount"] == "迟到次数"


def test_missing_dir_or_bad_yaml_refuses(tmp_path, knowledge_dir):
    with pytest.raises(KnowledgeError):
        KnowledgeBase.load(str(tmp_path / "nowhere"))
    bad = tmp_path / "bad"; bad.mkdir()
    (bad / "wecom_differences.py").write_bytes((pathlib.Path(knowledge_dir) / "wecom_differences.py").read_bytes())
    (bad / "external").mkdir()
    (bad / "external" / "wecom-differences.yaml").write_text("- id: R1\n  metric: Nope\n", encoding="utf-8")
    with pytest.raises(KnowledgeError, match="缺字段|取值"):
        KnowledgeBase.load(str(bad))


def test_anomaly_causes_load_from_internal_and_bad_entry_refuses(tmp_path, knowledge_dir):
    causes = AnomalyCauses.load(knowledge_dir)
    assert len(causes.entries) >= 10 and causes.entries[0]["id"] == "C1"
    assert all({"name", "looks", "against", "verify", "fix", "related"} <= set(e) for e in causes.entries)
    bad = tmp_path / "bad_causes"; (bad / "internal").mkdir(parents=True)
    (bad / "anomaly_causes.py").write_bytes((pathlib.Path(knowledge_dir) / "anomaly_causes.py").read_bytes())
    (bad / "internal" / "anomaly-causes.yaml").write_text("- id: C1\n  name: 只有名字\n", encoding="utf-8")
    with pytest.raises(KnowledgeError, match="缺字段"):
        AnomalyCauses.load(str(bad))


def test_side_reads_direction_words():
    assert side({"direction": "系统迟到少"}) == "ours_lower"
    assert side({"direction": "系统应出勤多 1 天"}) == "ours_higher"
    assert side({"direction": "系统早退多、旷工少"}) == "either" and side({"direction": "一致（2026-09-26 起）"}) == "either"


# 每种编号写法一条：括号里只有编号、编号带说明、编号列表、PR 号、裸编号、句中编号、「见 R」引用、日期不是编号
@pytest.mark.parametrize("raw, kept", [
    ("设计口径（D430）", "设计口径"),
    ("A17（HR 2026-09-18）", "HR 2026-09-18"),
    ("已修复，PR #157", "已修复"),
    ("用户 2026-09-20 定为对账排除项", "用户 2026-09-20 定为对账排除项"),
    ("B15（排班表导入）、H5（一车间轮班待 HR 登记）", "排班表导入、一车间轮班待 HR 登记"),
    ("设计口径（D1 系列）；企微另有加班列", "设计口径；企微另有加班列"),
    ("A13", ""),
    ("R3 / R5 同一套弹性算法", "同一套弹性算法"),
    ("用户 2026-09-26 细化 A15（D446）", "用户 2026-09-26 细化"),
    ("入职日前真有打卡的要核实入职日期（emp04，H8）", "入职日前真有打卡的要核实入职日期（emp04）"),
    ("剩下的 132 分钟差异是 R4（迟到超 60 分折旷工）", "剩下的 132 分钟差异是迟到超 60 分折旷工"),
    ("产假见 R33。若 HR 要按自然日计", "产假另有条目。若 HR 要按自然日计"),
    ("按 A18 暂不限制提交时间，通过了就计入", "按暂不限制提交时间，通过了就计入"),
    ("出差、外出按 1 分钟取整（用户 2026-09-26），HR 可能改成向下取整（H10）", "出差、外出按 1 分钟取整（用户 2026-09-26），HR 可能改成向下取整"),
])
def test_strip_codes_keeps_the_words(raw, kept):
    assert strip_codes(raw) == kept
