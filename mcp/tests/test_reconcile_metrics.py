import json

import httpx

from hrc_mcp import wecom_report
from hrc_mcp.backend import HrcApi
from hrc_mcp.knowledge import KnowledgeBase
from hrc_mcp.tools import explain_metric_gap, reconcile_metrics
from .schema_check import assert_matches_output_schema
from .tools.fixtures import BASE, EMPLOYEE, VIEW

PERIOD_URL = "/api/attendance/periods/2026-08/employees/{}"

def _employee(account: str, emp_id: str, name: str | None = None) -> dict:
    return {**EMPLOYEE, "id": emp_id, "name": name or account, "externalIds": [{"provider": 0, "value": account}]}


EMPLOYEES = [_employee("zhangsan", "e1"), _employee("lisi", "e2"), _employee("dup1", "e3", "同名"), _employee("dup2", "e4", "同名")]


def _wire(mock_api, knowledge_dir, views: dict[str, httpx.Response] | None = None) -> dict:
    """员工按 Filter 精确匹配姓名或账号；views 给出各员工周期视图的响应，默认全部返回 VIEW。返回每人周期端点的路由，便于数调用次数。"""
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)

    def employees(request: httpx.Request) -> httpx.Response:
        query = request.url.params.get("Filter")
        items = [e for e in EMPLOYEES if query in (e["name"], e["externalIds"][0]["value"])]
        return httpx.Response(200, json={"items": items, "totalCount": len(items)})

    mock_api.get("/api/attendance/employees").mock(side_effect=employees)
    views = views or {}
    return {e["id"]: mock_api.get(PERIOD_URL.format(e["id"])).mock(return_value=views.get(e["id"], httpx.Response(200, json=VIEW)))
            for e in EMPLOYEES}


async def _run(arguments: dict):
    return await reconcile_metrics.run(HrcApi(BASE), "tok", {"period": "2026-08", **arguments})


def _row(employee: str, metric: str, value, unit: str | None = None) -> dict:
    return {"employee": employee, "metric": metric, "their_value": value, **({"their_unit": unit} if unit else {})}


async def test_reconcile_classifies_four_buckets(mock_api, knowledge_dir):
    routes = _wire(mock_api, knowledge_dir)

    out = await _run({"their_source": "企微月报", "rows": [
        _row("zhangsan", "迟到", 0),                      # 一致
        _row("zhangsan", "实际出勤", 21),                 # 有差异，有已知条目
        _row("lisi", "请假时长", 12),                     # 有差异，没有已知条目
        _row("nobody", "实际出勤", 21),                   # 找不到人
        _row("zhangsan", "加班", 1),                      # 不认识的指标
        _row("zhangsan", "实际出勤", "abc"),              # 数字不合法
    ]})

    t = out.text
    assert out.is_error is False
    assert "没有找到「nobody」" in t and "没有「加班」这个指标" in t and "「abc」不是数字" in t
    # 按差异方向匹配到的条目只是可能原因，HR 转述时不能当成定论
    assert "按差异方向匹配，是可能原因" in t
    assert "R901" not in t and "张三" not in t
    s = out.structured
    assert [r["status"] for r in s["rows"]] == ["agree", "explained", "unexplained", "unmatched", "unmatched", "unmatched"]
    assert s["counts"] == {"agree": 1, "explained": 1, "unexplained": 1, "unmatched": 3, "missing": 0, "not_comparable": 0}
    assert routes["e1"].call_count == 1 and routes["e2"].call_count == 1
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def test_reconcile_rejects_over_max_rows(mock_api, knowledge_dir):
    routes = _wire(mock_api, knowledge_dir)

    out = await _run({"rows": [_row("zhangsan", "迟到", 0)] * (reconcile_metrics.MAX_ROWS + 1)})

    assert out.is_error is True and "分批" in out.text
    assert routes["e1"].call_count == 0


async def test_reconcile_partial_and_total_failure(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir, {"e2": httpx.Response(500, json={"error": {"message": "后端出错"}})})

    out = await _run({"rows": [_row("zhangsan", "迟到", 0), _row("lisi", "迟到", 0), _row("lisi", "实际出勤", 21)]})

    assert out.is_error is False and "没取到" in out.text and "lisi" in out.text
    assert [r["status"] for r in out.structured["rows"]] == ["agree", "missing", "missing"]

    _wire(mock_api, knowledge_dir, {"e1": httpx.Response(500, json={}), "e2": httpx.Response(500, json={})})
    out = await _run({"rows": [_row("zhangsan", "迟到", 0), _row("lisi", "迟到", 0)]})
    assert out.is_error is True and "没取到" in out.text


async def test_reconcile_day_status_and_unknown_metric_are_unmatched(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)

    out = await _run({"rows": [_row("zhangsan", "当天结果", "正常"), _row("zhangsan", "迟到分钟", 0), _row("zhangsan", "迟到", 0)]})

    assert out.is_error is False and "hrc_explain_day" in out.text
    assert [r["status"] for r in out.structured["rows"]] == ["unmatched", "unmatched", "agree"]
    options = out.text.split("可选：")[1].splitlines()[0]
    assert "迟到" in options and "当天结果" not in options


async def test_reconcile_same_name_is_unmatched_with_reason(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)

    out = await _run({"rows": [_row("同名", "迟到", 0), _row("lisi", "迟到", 0)]})

    assert "2 个人" in out.text and out.structured["counts"]["unmatched"] == 1


async def test_reconcile_404_goes_to_unmatched_with_the_reason_not_to_missing(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir, {"e2": httpx.Response(404, json={"error": {"message": "x"}})})

    out = await _run({"rows": [_row("zhangsan", "迟到", 0), _row("lisi", "迟到", 0)]})

    s = out.structured
    assert [r["status"] for r in s["rows"]] == ["agree", "unmatched"] and s["counts"]["missing"] == 0
    assert "没有这个人的排班或周期不存在" in s["rows"][1]["reason"]
    assert "没取到" not in out.text

    # 全员 404 也只是对不上，不是工具出错
    _wire(mock_api, knowledge_dir, {"e1": httpx.Response(404, json={}), "e2": httpx.Response(404, json={})})
    out = await _run({"rows": [_row("zhangsan", "迟到", 0), _row("lisi", "迟到", 0)]})
    assert out.is_error is False and out.structured["counts"]["unmatched"] == 2


async def test_reconcile_late_count_uses_late_minutes_entries(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)
    view = {**VIEW, "summary": {**VIEW["summary"], "lateCount": 2}}
    mock_api.get(PERIOD_URL.format("e1")).mock(return_value=httpx.Response(200, json=view))

    out = await _run({"rows": [_row("zhangsan", "迟到次数", 5)]})

    assert out.structured["rows"][0]["status"] == "explained" and out.structured["rows"][0]["diff"] == -3


def _mode_view(mode, days=None) -> httpx.Response:
    return httpx.Response(200, json={**VIEW, "summary": {**VIEW["summary"], "settlementMode": mode}, **({"days": days} if days else {})})


async def test_reconcile_not_comparable_bucket(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir, {"e1": _mode_view(1), "e2": _mode_view("PresumedPresent")})

    out = await _run({"their_source": "企微月报", "rows": [
        _row("zhangsan", "实际出勤", 21),                 # 人工核算：不比
        _row("lisi", "迟到", 5),                          # 全勤推定、打卡类：不比
        _row("lisi", "请假时长", 12),                     # 全勤推定、单据类：照比
        _row("dup1", "迟到", 0),                          # 系统核算：一致
    ]})

    s = out.structured
    assert [r["status"] for r in s["rows"]] == ["not_comparable", "not_comparable", "unexplained", "agree"]
    assert s["counts"]["not_comparable"] == 2 and s["counts"]["unmatched"] == 0
    assert s["rows"][0]["settlementMode"] == "人工核算" and "ours" not in s["rows"][0] and "diff" not in s["rows"][1]


async def test_reconcile_notes_presumed_days_inside_system_month(mock_api, knowledge_dir):
    days = [{**d, "settlementMode": 2} if d["date"] in ("2026-08-03", "2026-08-04") else d for d in VIEW["days"]]
    _wire(mock_api, knowledge_dir, {"e1": _mode_view(0, days)})

    out = await _run({"rows": [_row("zhangsan", "迟到次数", 2), _row("zhangsan", "请假时长", 8)]})

    basis = out.text.split("③ 依据")[1].split("④ 下一步")[0]
    assert "2 天按全勤推定" in basis and basis.count("按全勤推定") == 1
    assert "不比对" not in out.text.split("③ 依据")[0]


# ---- people 模式：整张企微月报 ----

SUMMARIES_URL = "/api/attendance/periods/2026-08/summaries"
DAY_FACTS_URL = "/api/attendance/periods/2026-08/day-facts"


def _summary(account: str, emp_id: str, **over) -> dict:
    base = {"employeeId": emp_id, "weComAccount": account, "employeeName": account, "departmentName": "研发部", "scheduledDays": 21,
            "actualWorkDays": 20, "totalWorkMinutes": 9600, "lateMinutes": 0, "earlyLeaveMinutes": 0, "absentMinutes": 0,
            "missingCheckInCount": 0, "missingCheckOutCount": 0, "makeupCount": 0, "outingMinutes": 0, "businessTripDays": 0,
            "businessTripMinutes": 0, "settlementMode": 0, "leaveByType": []}
    return {**base, **over}


def _wire_people(mock_api, knowledge_dir, summaries: list[dict], late_dates: dict[str, list[str]] | None = None):
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)
    mock_api.get(SUMMARIES_URL).mock(return_value=httpx.Response(200, json={"items": summaries, "totalCount": len(summaries)}))
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json={"code": "2026-08", "status": 0}))
    late_dates = late_dates or {}

    def facts(request: httpx.Request) -> httpx.Response:
        ids = request.url.params.get_list("EmployeeIds")
        items = [{"employeeId": i, "date": d, "lateMinutes": 5, "earlyLeaveMinutes": 0} for i in ids for d in late_dates.get(i, [])]
        return httpx.Response(200, json={"items": items if request.url.params.get("SkipCount") == "0" else [], "totalCount": len(ids)})

    return mock_api.get(DAY_FACTS_URL).mock(side_effect=facts)


def _person(account: str, **cells) -> dict:
    return {"account": account, **cells}


async def test_people_mode_happy_path(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1"), _summary("lisi", "e2")])

    out = await _run({"people": [_person("zhangsan", 应出勤天数="21", 实际出勤天数="20", 迟到时长="0", 休息天数="9"),
                                 _person("lisi", 应出勤天数="21", 实际出勤天数="19")]})

    assert out.is_error is False
    s = out.structured
    assert [p["account"] for p in s["people"]] == ["lisi"]
    col = s["people"][0]["columns"][0]
    assert col["column"] == "实际出勤天数" and col["theirs"] == "19" and col["ours"] == 20
    assert s["notComparedColumns"] == {"休息天数": 1} and s["onlyInWeCom"] == [] and s["onlyInHrc"] == []
    assert s["columnCounts"]["differ"] == 1 and s["columnCounts"]["agree"] == 4


async def test_bad_people_input_refused_without_backend_call(mock_api, knowledge_dir):
    summaries = mock_api.get(SUMMARIES_URL)

    both = await _run({"rows": [_row("zhangsan", "迟到", 0)], "people": [_person("zhangsan")]})
    neither = await _run({})
    over_cap = await _run({"people": [_person(f"u{i}") for i in range(wecom_report.MAX_PEOPLE_PER_CALL + 1)]})
    duplicate = await _run({"people": [_person("Zhangsan"), _person("zhangsan")]})

    assert all(o.is_error for o in (both, neither, over_cap, duplicate))
    assert "rows" in both.text and "people" in both.text
    assert "100" in over_cap.text and "分批" in over_cap.text
    assert "账号重复" in duplicate.text
    assert summaries.call_count == 0


async def test_only_in_hrc_needs_all_batches(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1"), _summary("lisi", "e2"), _summary("wangwu", "e3"),
                                           _summary(None, "e4", employeeName="无号", departmentName="财务部")])
    batch = [_person("zhangsan", 应出勤天数="21")]

    middle = await _run({"people": batch})
    last = await _run({"people": batch, "last_batch": True, "seen_accounts": ["lisi"]})

    assert middle.structured["onlyInHrc"] == []
    assert last.structured["onlyInHrc"] == [{"account": "wangwu", "name": "wangwu", "department": "研发部"},
                                            {"account": None, "name": "无号", "department": "财务部"}]


async def test_day_facts_only_for_needed_people(mock_api, knowledge_dir):
    facts = _wire_people(mock_api, knowledge_dir, [
        _summary("zhangsan", "e1", lateMinutes=30),       # 我们有迟到分钟：要逐日
        _summary("lisi", "e2"),                           # 两边都 0：不要
        _summary("wangwu", "e3", lateMinutes=10, settlementMode=1),  # 人工核算不比：不要
    ], late_dates={"e1": ["2026-08-03", "2026-08-04"]})

    out = await _run({"people": [_person("zhangsan", 迟到次数="2", 迟到时长="30"), _person("lisi", 迟到次数="0"),
                                 _person("wangwu", 迟到次数="1")]})

    assert out.is_error is False
    assert facts.call_count >= 1
    assert all(call.request.url.params.get_list("EmployeeIds") == ["e1"] for call in facts.calls)
    assert out.structured["people"] == []
    assert out.structured["counts"]["notCompared"] == 1


async def test_stale_period_note_first(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1")])
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(
        200, json={"code": "2026-08", "status": 0, "configChangedSinceLastRun": True, "configChangedAtUtc": "2026-09-05T03:00:00Z",
                   "lastRunId": "r1", "summarizedAtUtc": "2026-09-01T00:00:00Z"}))

    out = await _run({"people": [_person("zhangsan", 应出勤天数="21")]})

    conclusion = out.text.split("② 结论 ")[1]
    assert conclusion.index("可能已过时") < conclusion.index("全员对账")


async def test_people_output_matches_schema(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1"), _summary("lisi", "e2", settlementMode=1), _summary("wangwu", "e3")])

    out = await _run({"people": [_person("zhangsan", 应出勤天数="22", 迟到次数="x", 加班时长="1", 神秘列="1"),
                                 _person("lisi", 应出勤天数="21"), _person("ghost", 应出勤天数="21")], "last_batch": True})

    assert_matches_output_schema(reconcile_metrics.SPEC, out)
    assert out.structured["unknownColumns"] == {"神秘列": 1}
    assert [p["account"] for p in out.structured["onlyInWeCom"]] == ["ghost"]


async def test_per_column_counts_and_totals(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("a1", "e1"), _summary("a2", "e2", actualWorkDays=19), _summary("a3", "e3", settlementMode=1)])

    out = await _run({"people": [_person("a1", 实际出勤天数="20"), _person("a2", 实际出勤天数="20"), _person("a3", 实际出勤天数="20")]})

    assert out.structured["columns"]["实际出勤天数"] == {"unit": "天", "agree": 1, "differ": 1, "notCompared": 1, "theirsTotal": 40, "oursTotal": 39}


async def test_presumed_note_in_mixed_batch_and_manual_only_counts_e(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("m1", "e1", settlementMode=1), _summary("p1", "e2", settlementMode=2), _summary("s1", "e3")])

    out = await _run({"people": [_person("m1", 应出勤天数="21"), _person("p1", 应出勤天数="21", 迟到时长="0"), _person("s1", 应出勤天数="21")]})

    assert out.structured["counts"]["notCompared"] == 1 and out.structured["counts"]["agree"] == 2
    assert "p1" in out.text


async def test_nothing_compared_counted(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("a1", "e1")])

    out = await _run({"people": [_person("a1", 休息天数="9")]})

    assert out.structured["counts"]["nothingCompared"] == 1


async def test_empty_summaries_is_not_only_in_wecom(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [])

    out = await _run({"people": [_person("a1", 应出勤天数="21")]})

    assert out.is_error is True and "还没有汇总数据" in out.text and "只在企微" not in out.text


async def test_known_differences_grouped_by_claim(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("a1", "e1", actualWorkDays=20), _summary("a2", "e2", actualWorkDays=20),
                                           _summary("a3", "e3", scheduledDays=20)])

    out = await _run({"people": [_person("a1", 实际出勤天数="21"), _person("a2", 实际出勤天数="21"), _person("a3", 应出勤天数="21")]})

    group = out.structured["knownGroups"]
    assert group == [{"claim": "实际出勤 = 有出勤的天，不扣请假", "category": "B", "authority": "ours", "accounts": ["a1", "a2"]}]
    assert "R901" not in out.text
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def test_hundred_person_output_stays_within_client_limit(mock_api, knowledge_dir):
    import json
    summaries = [_summary(f"u{i:03d}", f"e{i}", actualWorkDays=20) for i in range(100)]
    _wire_people(mock_api, knowledge_dir, summaries)
    people = [_person(f"u{i:03d}", 应出勤天数="21", 实际出勤天数="21", 迟到时长="10", 早退时长="5",
                      **({"实际工作时长": "999"} if i % 20 == 0 else {})) for i in range(100)]

    out = await _run({"people": people, "last_batch": True})

    s = out.structured
    assert len(s["knownGroups"]) >= 3 and all(len(g["accounts"]) == 100 for g in s["knownGroups"])
    assert len(s["people"]) == 5 and all(len(p["columns"]) == 1 for p in s["people"])
    size = len(json.dumps({"answer": out.text, **s}, ensure_ascii=False))
    print("structuredContent chars:", size)
    assert size < 25000
    assert "等 100 人" in out.text
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


# ---- upload 模式：按上传编号一次比完 ----

def _hr_token(sub: str = "u1") -> str:
    import jwt
    return jwt.encode({"sub": sub, "exp": 4_000_000_000}, "k" * 32, algorithm="HS256")


def _stored(people: list[dict], user_id: str = "u1", period: str = "2026-08") -> str:
    import time
    from hrc_mcp.reconcile_sheet import ReportSheet
    from hrc_mcp.reconcile_uploads import ReconcileLink, ReconcileUploadStore
    from hrc_mcp.tools import reconcile_link
    reconcile_link.STORE = ReconcileUploadStore()
    parsed = [wecom_report.parse_person(p) for p in people]
    link = ReconcileLink(user_id, "HR", None, period, time.time() + 600)
    token, upload_id = reconcile_link.STORE.issue(link)
    reconcile_link.STORE.put(token, ReportSheet([k for k in people[0]], parsed))
    return upload_id


async def _run_upload(upload_id: str, token: str | None = None, **extra):
    return await reconcile_metrics.run(HrcApi(BASE), token or _hr_token(), {"period": "2026-08", "upload": upload_id, **extra})


async def test_upload_mode_compares_whole_sheet_once(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1"), _summary("lisi", "e2"), _summary("wangwu", "e3")])
    upload_id = _stored([_person("zhangsan", 应出勤天数="21", 实际出勤天数="20"), _person("lisi", 应出勤天数="21", 实际出勤天数="21")])

    out = await _run_upload(upload_id)

    s = out.structured
    assert s["mode"] == "people" and s["counts"]["people"] == 2 and s["counts"]["agree"] == 1 and s["counts"]["differ"] == 1
    # 一次比完整张表，不用等最后一批就能列出只在 HR.C 的人
    assert s["lastBatch"] is True and [p["account"] for p in s["onlyInHrc"]] == ["wangwu"]
    assert "last_batch" not in out.text
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def test_upload_ignores_the_per_batch_cap(mock_api, knowledge_dir):
    n = wecom_report.MAX_PEOPLE_PER_CALL + 20
    _wire_people(mock_api, knowledge_dir, [_summary(f"u{i}", f"e{i}") for i in range(n)])
    out = await _run_upload(_stored([_person(f"u{i}", 应出勤天数="21") for i in range(n)]))
    assert out.structured["outcome"] == "ok" and out.structured["counts"]["people"] == n


async def test_upload_refusals_keep_the_upload(mock_api, knowledge_dir):
    from hrc_mcp.tools import reconcile_link
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1")])

    upload_id = _stored([_person("zhangsan", 应出勤天数="21")], user_id="u1")
    other_user = await _run_upload(upload_id, token=_hr_token("u2"))
    assert other_user.is_error and other_user.structured["outcome"] == "upload_forbidden"
    assert reconcile_link.STORE.upload(upload_id) is not None

    missing = await _run_upload("nope")
    assert missing.is_error and missing.structured["outcome"] == "upload_missing" and "hrc_reconcile_link" in missing.text

    both = await _run_upload(upload_id, people=[_person("zhangsan")])
    assert both.is_error and both.structured["outcome"] == "bad_input"

    july = _stored([_person("zhangsan", 应出勤天数="21")], period="2026-07")
    assert (await _run_upload(july)).structured["outcome"] == "period_mismatch"

    ghost = _stored([_person("ghost", 应出勤天数="21")])
    unmatched = await _run_upload(ghost)
    assert unmatched.is_error and unmatched.structured["outcome"] == "no_account_matched"
    assert reconcile_link.STORE.upload(ghost) is not None


async def test_upload_deleted_after_success_kept_after_failure(mock_api, knowledge_dir):
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)
    mock_api.get(SUMMARIES_URL).mock(return_value=httpx.Response(500, json={"error": {"message": "boom"}}))
    upload_id = _stored([_person("zhangsan", 应出勤天数="21")])
    from hrc_mcp.tools import reconcile_link

    failed = await _run_upload(upload_id)
    assert failed.is_error and reconcile_link.STORE.upload(upload_id) is not None

    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1")])
    ok = await _run_upload(upload_id)
    assert ok.structured["outcome"] == "ok" and reconcile_link.STORE.upload(upload_id) is None


async def test_334_person_sheet_output_stays_within_client_limit(mock_api, knowledge_dir):
    import json
    n = 334
    # 照真实月报的比例：大多数人一致，一批人落在同一条已知差异，约 5% 需要查，少数只在一边
    summaries = [_summary(f"w{i:03d}", f"e{i}", actualWorkDays=20 if i % 4 == 0 else 21) for i in range(n - 8)]
    summaries += [_summary(f"h{i:03d}", f"eh{i}") for i in range(4)]
    _wire_people(mock_api, knowledge_dir, summaries)
    people = [_person(f"w{i:03d}", 应出勤天数="21", 实际出勤天数="21", 迟到时长="0", 早退时长="0", 缺卡次数="0",
                      **({"实际工作时长": "999"} if i % 20 == 0 else {})) for i in range(n - 8)] \
        + [_person(f"x{i:03d}", 应出勤天数="21") for i in range(8)]
    upload_id = _stored(people)

    out = await _run_upload(upload_id)

    s = out.structured
    assert s["outcome"] == "ok" and s["counts"]["people"] == n and s["counts"]["onlyInWeCom"] == 8 and s["counts"]["onlyInHrc"] == 4
    assert s["knownGroups"] and 10 <= len(s["people"]) <= 30
    size = len(json.dumps({"answer": out.text, **s}, ensure_ascii=False))
    print("structuredContent chars:", size)
    assert size < 25000
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def _all_differing(mock_api, knowledge_dir, n: int, columns: dict):
    _wire_people(mock_api, knowledge_dir, [_summary(f"d{i:03d}", f"e{i}") for i in range(n)])
    return [_person(f"d{i:03d}", **{k: str(int(v) + i % 5) for k, v in columns.items()}) for i in range(n)]


def _chars(out) -> int:
    return len(json.dumps({"answer": out.text, **out.structured}, ensure_ascii=False))


async def test_upload_all_differing_stays_within_client_limit_and_folds_the_rest(mock_api, knowledge_dir):
    people = await _all_differing(mock_api, knowledge_dir, 334, {"应出勤天数": 25, "缺卡次数": 4, "外出": 9})

    out = await _run_upload(_stored(people))

    s = out.structured
    print("334 x 3 columns, structuredContent chars:", _chars(out), {k: len(json.dumps(v, ensure_ascii=False)) for k, v in s.items()}, len(out.text))
    assert _chars(out) < 25000
    assert s["counts"]["needsCheckPeople"] == 334 and s["counts"]["needsCheckShown"] == reconcile_people_limit()
    assert len(s["people"]) == reconcile_people_limit()
    assert sum(v["count"] for v in s["needsCheckByColumn"].values()) == (334 - reconcile_people_limit()) * 3
    assert sum(len(v["items"]) for v in s["needsCheckByColumn"].values()) == 100
    folded_only = len({i["account"] for v in s["needsCheckByColumn"].values() for i in v["items"]})
    assert s["counts"]["needsCheckShown"] + folded_only + s["counts"]["needsCheckOmitted"] == s["counts"]["needsCheckPeople"]
    assert f"其中 {s['counts']['needsCheckOmitted']} 人没有列出明细" in out.text and "912" not in out.text
    assert all({"account", "theirs", "ours"} <= set(i) for v in s["needsCheckByColumn"].values() for i in v["items"])
    assert "需要查的共 334 人" in out.text and "没有列出明细" in out.text and "全表 334 人" in out.text
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def test_people_mode_hundred_all_differing_stays_within_client_limit(mock_api, knowledge_dir):
    people = await _all_differing(mock_api, knowledge_dir, 100, {"应出勤天数": 25, "缺卡次数": 4, "外出": 9})
    out = await _run({"people": people, "last_batch": True})
    print("100 x 3 columns, structuredContent chars:", _chars(out))
    assert _chars(out) < 25000 and "本批 100 人" in out.text
    assert out.structured["counts"]["needsCheckPeople"] == 100 and len(out.structured["people"]) == reconcile_people_limit()
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def test_needs_check_sorted_by_largest_gap_first(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary("small", "e1"), _summary("big", "e2")])
    out = await _run({"people": [_person("small", 应出勤天数="22"), _person("big", 应出勤天数="30")], "last_batch": True})
    assert [p["account"] for p in out.structured["people"]] == ["big", "small"]

    # 差距相同按账号排，与输入顺序无关
    _wire_people(mock_api, knowledge_dir, [_summary(a, f"e{i}") for i, a in enumerate(["b", "a", "c"])])
    out = await _run({"people": [_person(a, 应出勤天数="22") for a in ["c", "a", "b"]], "last_batch": True})
    assert [p["account"] for p in out.structured["people"]] == ["a", "b", "c"]


def reconcile_people_limit() -> int:
    from hrc_mcp.tools import reconcile_people
    return reconcile_people._CHECK_DETAIL_LIMIT


async def test_manual_settlement_list_is_capped_in_text(mock_api, knowledge_dir):
    _wire_people(mock_api, knowledge_dir, [_summary(f"m{i:02d}", f"e{i}", settlementMode=1) for i in range(60)])
    out = await _run({"people": [_person(f"m{i:02d}", 应出勤天数="21") for i in range(60)], "last_batch": True})
    assert "等共 60 人" in out.text and "m59" not in out.text and out.structured["counts"]["notCompared"] == 60


async def test_upload_with_almost_no_matches_stays_within_client_limit(mock_api, knowledge_dir):
    matched = 5
    _wire_people(mock_api, knowledge_dir, [_summary(f"w{i:03d}", f"e{i}") for i in range(matched)]
                 + [_summary(f"h{i:03d}", f"eh{i}") for i in range(334)])
    out = await _run_upload(_stored([_person(f"w{i:03d}", 应出勤天数="21") if i < matched else _person(f"x{i:03d}", 应出勤天数="21")
                                     for i in range(334)]))
    s = out.structured
    assert _chars(out) < 25000
    assert s["counts"]["onlyInWeCom"] == 329 and len(s["onlyInWeCom"]) == 100 and len(s["onlyInHrc"]) == 100
    assert s["counts"]["onlyInHrc"] == 334 and "结构化结果里只带前 100 人" in out.text
    assert_matches_output_schema(reconcile_metrics.SPEC, out)


async def test_reupload_during_comparison_survives_the_discard(mock_api, knowledge_dir):
    from hrc_mcp.reconcile_sheet import ReportSheet
    from hrc_mcp.tools import reconcile_link
    _wire_people(mock_api, knowledge_dir, [_summary("zhangsan", "e1")])
    upload_id = _stored([_person("zhangsan", 应出勤天数="21")])
    store = reconcile_link.STORE
    link_token = next(iter(store._links))
    first = store.upload(upload_id)

    def reupload(request: httpx.Request) -> httpx.Response:
        store.put(link_token, ReportSheet(first.header, first.people))
        return httpx.Response(200, json={"items": [_summary("zhangsan", "e1")], "totalCount": 1})

    mock_api.get(SUMMARIES_URL).mock(side_effect=reupload)
    out = await _run_upload(upload_id)

    assert out.structured["outcome"] == "ok"
    assert store.upload(upload_id) is not None and store.upload(upload_id) is not first
