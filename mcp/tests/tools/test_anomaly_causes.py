import re

from hrc_mcp.backend import HrcApi
from hrc_mcp.knowledge import AnomalyCauses
from hrc_mcp.tools import anomaly_causes
from ..schema_check import assert_matches_output_schema
from .fixtures import BASE


async def _run():
    return await anomaly_causes.run(HrcApi(BASE), "tok", {})


async def test_lists_every_cause_with_how_to_check(knowledge_dir):
    anomaly_causes.CAUSES = AnomalyCauses.load(knowledge_dir)
    try:
        out = await _run()
    finally:
        anomaly_causes.CAUSES = None
    rows = out.structured["causes"]
    assert not out.is_error and len(rows) == len(AnomalyCauses.load(knowledge_dir).entries)
    first = rows[0]
    assert first["id"] == "C1" and first["name"] and first["looks"] and first["verify"]
    # 相关企微差异拆成编号列表，「无」为空列表；「全部」不混进编号列表，单列成 relatedAll
    assert all(isinstance(r["related"], list) and isinstance(r["relatedAll"], bool) for r in rows)
    assert any(r["related"] == [] and not r["relatedAll"] for r in rows) and all(re.fullmatch(r"R\d+", x) for r in rows for x in r["related"])
    assert any(r["relatedAll"] and r["related"] == [] for r in rows)
    # 文字只说原因的名字，不出 C / R 编号
    assert "某天的日历设错" in out.text and not re.search(r"\b[CR]\d+\b", out.text)
    assert_matches_output_schema(anomaly_causes.SPEC, out)


async def test_not_loaded_is_an_error():
    anomaly_causes.CAUSES = None
    out = await _run()
    assert out.is_error and "没装载" in out.text
    assert_matches_output_schema(anomaly_causes.SPEC, out)
