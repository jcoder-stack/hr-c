from hrc_mcp import bulk


def batch(**kw):
    return {"created": 0, "updated": 0, "revoked": 0, "skipped": 0, "failed": 0, "failureMessage": None, "rows": [], **kw}


def task(**kw):
    roster = {"id": "i1", "kind": 9, "sheet": "花名册", "executionOrder": 1, "excluded": False, "totalRows": 342, "dataFrom": None, "dataTo": None,
              "parseErrorCount": 0, "issues": [], "previewBatch": batch(created=10, updated=332, rows=[{"message": "3 个账号将按姓名自动绑定"}]), "outcome": 0}
    punch = {"id": "i2", "kind": 0, "sheet": "打卡详情", "executionOrder": 2, "excluded": False, "totalRows": 9000, "dataFrom": "2026-09-01",
             "dataTo": "2026-09-30", "parseErrorCount": 2, "dominantMonth": "2026-08-01", "outcome": 0,
             "issues": [{"kind": 0, "rowNo": 17, "account": "zhangsan", "message": "打卡时间无法解析", "count": 1}]}
    leave = {"id": "i3", "kind": 1, "sheet": "假勤管理-请假", "executionOrder": 3, "excluded": False, "totalRows": 120, "dataFrom": "2026-07-01",
             "dataTo": "2026-10-01", "parseErrorCount": 0, "outcome": 0, "issues": [{"kind": 1, "message": "育儿假", "count": 4}]}
    base = {
        "id": "t1", "status": 1, "month": "2026-09-01", "recalculatePeriods": ["2026-09"], "blockers": [], "stopReason": None, "waitTimedOut": False,
        "files": [
            {"fileName": "花名册.xlsx", "recognition": 2, "items": [roster]},
            {"fileName": "考勤.xlsx", "recognition": 2, "items": [leave, punch]},
            {"fileName": "无关.xlsx", "recognition": 5, "message": "没有认出任何一种导出", "items": []},
        ],
        "estimatedPeriods": [{"periodCode": "2026-07", "skip": 1}, {"periodCode": "2026-08", "skip": None}, {"periodCode": "2026-09", "skip": None}],
        "periods": [], "pendingAccountCount": 0, "pendingRowCount": 0,
    }
    base.update(kw)
    return base


def test_items_follow_execution_order_not_file_order():
    assert [i["id"] for _, i in bulk.items(task())] == ["i1", "i2", "i3"]


def test_preview_tells_what_will_happen_and_what_will_not():
    text = bulk.render_preview(task())
    assert "新增 10" in text and "更新 332" in text and "无关.xlsx" in text and "育儿假" in text
    assert "不一致" in text          # 打卡集中在 8 月，所属月份是 9 月
    assert "已封账" in text and "2026-08：未勾选" in text and "2026-09：会重算" in text


def test_blockers_are_listed_in_hr_words():
    t = task(blockers=[2, "RosterNeverImported"])
    words = bulk.blockers(t)
    assert len(words) == 2 and all("花名册" in w and "RosterNeverImported" not in w for w in words)
    assert "不能开始" in bulk.render_preview(t)


def test_execution_reports_results_pending_accounts_and_run_progress():
    t = task(status=4, pendingAccountCount=3, pendingRowCount=41,
             periods=[{"periodCode": "2026-08", "runId": None, "skip": 4}, {"periodCode": "2026-09", "runId": "r9", "runStatus": 1, "skip": None}])
    for _, i in bulk.items(t):
        i["outcome"] = 1
        i["batch"] = batch(created=5, updated=7, skipped=2, rows=[{"message": "本批涉及员工中 2 人无考勤组分配"}])
    text = bulk.render_execution(t, {"r9": {"status": 1, "succeeded": 3000, "failed": 0, "totalDays": 9000}})
    assert "新增 5" in text and "2 人无考勤组分配" in text
    assert "3 个账号" in text and "41 行" in text and "hrc_list_unbound_accounts" in text
    assert "2026-09：运行中" in text and "3000/9000" in text


def test_stop_reason_stops_a_stopped_task_but_is_only_a_note_on_a_completed_one():
    stopped = bulk.render_execution(task(status=6, stopReason="花名册导入失败：缺少列 一级部门"), {})
    completed = bulk.render_execution(task(status=5, stopReason="有文件整份导入失败，本次未自动核算，处理后请到【考勤周期】重算"), {})
    assert "缺少列 一级部门" in stopped and "后面的文件都没有导入" in stopped
    assert "未自动核算" in completed and "后面的文件都没有导入" not in completed and "已停止" not in completed


def test_failure_reason_is_kept_when_the_item_also_has_a_batch():
    t = task(status=6)
    _, failed = bulk.items(t)[1]
    failed.update(outcome=2, batch=batch(failed=3), failureMessage="第 5 列缺失")
    assert "第 5 列缺失" in bulk.render_execution(t, {})


def test_missing_enum_values_do_not_print_none():
    t = task()
    t["files"][2]["recognition"] = None
    t["files"][0]["items"][0]["outcome"] = None
    assert "None" not in bulk.render_preview(t)
    assert "None" not in bulk.render_execution(t, {})


def test_period_that_failed_to_start_and_a_wait_timeout_are_recalculated_in_the_chat():
    # 用户要求导入到重算都在对话里做完，不让 HR 去网页
    t = task(status=5, waitTimedOut=True, periods=[{"periodCode": "2026-09", "runId": None, "skip": 5}])
    text = bulk.render_execution(t, {})
    assert "2026-09：未能发起" in text and "hrc_recalculate" in text and "【考勤周期】" not in text


def _named(name: str, month: str = "2026-09-01") -> dict:
    t = task(month=month)
    t["files"][0]["fileName"] = name
    return t


def test_roster_named_for_another_month_is_flagged_before_start():
    # 花名册里没有日期，按所属月份写入；9 月的花名册进了 8 月的任务会改写 8 月且不能回滚
    text = bulk.render_preview(_named("2026.09考勤花名册.xlsx", month="2026-08-01"))
    assert "月份对不上" in text
    assert not bulk.month_warnings(_named("2026.09考勤花名册.xlsx"))
    # 没写月份、或写了几个月份的不猜
    assert not bulk.month_warnings(_named("花名册2026.08-2026.09.xlsx"))


def test_reasons_group_rows_that_differ_only_by_dates():
    detail = {"rows": [
        {"rowNo": 3, "outcome": 0, "employeeExternalId": "a1", "message": "与现有手工分配 2026-07-01~2026-07-20 重叠，请先处理"},
        {"rowNo": 9, "outcome": 0, "employeeExternalId": "a2", "message": "与现有手工分配 2026-06-01~2026-06-27 重叠，请先处理"},
        {"rowNo": 12, "outcome": 0, "employeeExternalId": "a3", "message": "账号未建档"},
        {"rowNo": 0, "outcome": 2, "message": "整批提示"},
        {"rowNo": 15, "outcome": 3, "message": "无需打卡"}]}
    lines = bulk.reason_lines(detail)
    assert len(lines) == 2 and "失败 2 行：与现有手工分配 … 重叠" in lines[0] and "失败 1 行：账号未建档" in lines[1]


def test_card_preview_marks_what_blocks_or_fails_red_and_what_needs_a_look_orange():
    p = bulk.preview_struct(task(blockers=["RosterNeverImported"]))
    levels = [(n["level"], n["text"][:12]) for n in p["notices"]]
    errors = [t for lv, t in levels if lv == "error"]
    warnings = [n["text"] for n in p["notices"] if n["level"] == "warning"]
    assert levels[0][0] == "error" and all(lv != "info" for lv, _ in levels)
    assert len(errors) == 3  # 不能开始、解析失败、请假类型未映射
    # 花名册试运行的整批提示（如没有档案编号、按姓名识别）要 HR 留意，标橙色
    assert "3 个账号将按姓名自动绑定" in warnings
    assert any("无关.xlsx" == n["file"] for n in p["notices"])
    assert {c["kind"]: c["found"] for c in p["checklist"]} == {"花名册": True, "打卡": True, "请假": True, "外出": False, "出差": False, "补卡": False, "排班表": False}
    assert p["trials"] == [{"file": "花名册.xlsx", "kind": "HR 花名册", "failure": None, "created": 10, "updated": 332, "revoked": 0, "skipped": 0, "failed": 0}]
    assert "preview" in bulk.summary(task()) and "preview" not in bulk.summary(task(status=5))
