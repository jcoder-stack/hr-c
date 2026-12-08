#!/usr/bin/env python3
"""企微接口的本机替身：连不上企微（不在内网、出口 IP 没进可信名单、没有密钥）时，用它把同步整条链路跑起来。

用法：
    python3 tools/wecom-mock.py --data <数据集.json> [--port 18090]
    后端启动时加环境变量 Attendance__WeCom__ApiBaseUrl=http://127.0.0.1:18090/cgi-bin/

只覆盖同步用到的接口：gettoken、user/simplelist、checkin/getcheckindata、checkin/getcheckin_daydata、
oa/getapprovalinfo、oa/getapprovaldetail。CorpId 与 Secret 填什么都放行。

数据集（含真实账号时不要提交进仓库）：
    {
      "members":  [{"userid": "zhangsan", "name": "张三"}],
      "rules":    {"zhangsan": {"groupid": 131, "groupname": "考勤组7", "work_sec": 30600, "off_work_sec": 64800}},
      "punches":  [{"userid": "zhangsan", "time": "2026-11-03 08:27"}],
      "synthesize_from": "2026-11-13",
      "approvals": [
        {"sp_no": "202611100001", "record_type": 1, "userid": "zhangsan", "status": 2,
         "apply_time": "2026-11-10 09:12", "done_time": "2026-11-10 10:30", "reason": "看病",
         "type_name": "事假", "unit": "hour", "begin": "2026-11-11 13:30", "end": "2026-11-11 18:00", "duration_sec": 16200},
        {"sp_no": "202611120002", "record_type": 2, "userid": "zhangsan", "status": 1,
         "apply_time": "2026-11-12 08:40", "state": "上班-未打卡", "time": "2026-11-12 08:30", "day": "2026-11-12"}
      ]
    }
punches 是原样返回的打卡（本地时间）；synthesize_from 起的工作日（周一到周五）没有现成打卡的人，按他的规则各造一上一下两张卡，
时间由账号和日期决定，重复请求结果不变。日报对每个成员、范围内到今天为止的每一天都返回一行。
approvals 是审批单：record_type 1 请假、2 补卡、3 出差、4 外出；status 照企微 sp_status（1 审批中、2 已通过、3 已驳回、4 已撤销、
6 通过后撤销）。请假、出差、外出给 unit（hour 或 halfday）、begin、end、duration_sec，请假另给 type_name；halfday 的起止写
00:00（上午）或 12:00（下午）。补卡给 state、time、day。列表按提交时间和 record_type 过滤，详情按单号取；数据集里没有的单号返回查不到。

验收时模拟故障（如出口 IP 被拒）：
    curl -X POST 'http://127.0.0.1:18090/__mock/fail?errcode=60020&errmsg=not+allow+to+access+from+your+ip'
    curl -X POST 'http://127.0.0.1:18090/__mock/clear'
    curl 'http://127.0.0.1:18090/__mock/stats'
"""
import argparse
import hashlib
import json
from datetime import date, datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

TZ = timezone(timedelta(hours=8))
STATE = {"fail": None, "calls": {}}
DATA = {}


def local_midnight(day: date) -> datetime:
    return datetime(day.year, day.month, day.day, tzinfo=TZ)


def offset_minutes(userid: str, day: date, salt: str, spread: int) -> int:
    digest = hashlib.sha256(f"{userid}|{day.isoformat()}|{salt}".encode()).digest()
    return digest[0] % spread


def rule_of(userid: str) -> dict:
    return DATA["rules"].get(userid) or {"groupid": 0, "groupname": "", "work_sec": 0, "off_work_sec": 0}


def punches_between(userids: set, start: int, end: int) -> list:
    """现成打卡 + 合成打卡，按 userid 与时间窗过滤；返回 (userid, unix 秒)。"""
    result = []
    covered = set()
    for userid in userids:
        for ts, day in DATA["given"].get(userid, ()):
            covered.add((userid, day))
            if start <= ts <= end:
                result.append((userid, ts))
    first = DATA.get("synthesize_from")
    if first:
        today = datetime.now(TZ).date()
        day = max(first, datetime.fromtimestamp(start, TZ).date() - timedelta(days=1))
        while day <= min(today, datetime.fromtimestamp(end, TZ).date()):
            if day.weekday() < 5:
                for userid in userids:
                    rule = rule_of(userid)
                    if (userid, day) in covered or not rule["off_work_sec"]:
                        continue
                    base = int(local_midnight(day).timestamp())
                    for ts in (base + rule["work_sec"] - 60 * offset_minutes(userid, day, "in", 12),
                               base + rule["off_work_sec"] + 60 * offset_minutes(userid, day, "out", 25)):
                        if start <= ts <= end and ts <= datetime.now(TZ).timestamp():
                            result.append((userid, ts))
            day += timedelta(days=1)
    return sorted(result)


def unix(text: str) -> int:
    fmt = "%Y-%m-%d %H:%M" if " " in text else "%Y-%m-%d"
    return int(datetime.strptime(text, fmt).replace(tzinfo=TZ).timestamp())


def approval_numbers(body: dict) -> dict:
    filters = {f.get("key"): f.get("value") for f in body.get("filters") or []}
    start, end = int(body["starttime"]), int(body["endtime"])
    numbers = [a["sp_no"] for a in DATA["approvals"].values()
               if start <= unix(a["apply_time"]) <= end
               and ("record_type" not in filters or str(a["record_type"]) == str(filters["record_type"]))
               and ("creator" not in filters or a["userid"] == filters["creator"])]
    return {"errcode": 0, "errmsg": "ok", "sp_no_list": sorted(numbers), "new_next_cursor": ""}


def approval_detail(body: dict) -> dict:
    a = DATA["approvals"].get(str(body.get("sp_no")))
    if a is None:
        return {"errcode": 301025, "errmsg": "mock: approval not found"}
    contents = []
    if a.get("reason"):
        contents.append({"control": "Textarea", "id": "mock-reason", "title": [{"text": "事由", "lang": "zh_CN"}],
                         "value": {"text": a["reason"]}})
    if a["record_type"] == 2:
        contents.append({"control": "PunchCorrection", "id": "mock-correction", "value": {"punch_correction": {
            "state": a.get("state", ""), "time": unix(a["time"]), "daymonthyear": unix(a["day"]) if a.get("day") else 0}}})
    else:
        date_range = {"type": a["unit"], "new_begin": unix(a["begin"]), "new_end": unix(a["end"]), "new_duration": int(a["duration_sec"])}
        if a["record_type"] == 1:
            contents.append({"control": "Vacation", "id": "mock-vacation", "value": {"vacation": {
                "selector": {"type": "single", "options": [{"key": "1", "value": [{"text": a["type_name"], "lang": "zh_CN"}]}]},
                "attendance": {"date_range": date_range, "type": 1}}}})
        else:
            contents.append({"control": "Attendance", "id": "mock-attendance", "value": {"attendance": {
                "date_range": date_range, "type": a["record_type"]}}})
    record = []
    if a.get("done_time"):
        record.append({"sp_status": a["status"], "approverattr": 1, "details": [
            {"approver": {"userid": a.get("approver", "")}, "speech": a.get("speech", ""), "sp_status": a["status"], "sptime": unix(a["done_time"])}]})
    return {"errcode": 0, "errmsg": "ok", "info": {
        "sp_no": a["sp_no"], "sp_name": "", "sp_status": a["status"], "template_id": "mock",
        "apply_time": unix(a["apply_time"]), "applyer": {"userid": a["userid"], "partyid": "1"},
        "sp_record": record, "notifyer": [], "comments": [], "apply_data": {"contents": contents}}}


def checkin_data(body: dict) -> dict:
    userids = set(body.get("useridlist") or []) & DATA["member_ids"]
    rows = []
    for userid, ts in punches_between(userids, int(body["starttime"]), int(body["endtime"])):
        rule = rule_of(userid)
        seconds = ts - int(local_midnight(datetime.fromtimestamp(ts, TZ).date()).timestamp())
        rows.append({
            "userid": userid, "groupname": rule["groupname"], "groupid": rule["groupid"],
            "checkin_type": "上班打卡" if seconds < 13 * 3600 else "下班打卡", "exception_type": "",
            "checkin_time": ts, "sch_checkin_time": 0, "location_title": "", "location_detail": "",
            "wifiname": "", "notes": "", "deviceid": "mock",
        })
    return {"errcode": 0, "errmsg": "ok", "checkindata": rows}


def day_data(body: dict) -> dict:
    userids = set(body.get("useridlist") or []) & DATA["member_ids"]
    start, end = int(body["starttime"]), int(body["endtime"])
    today = datetime.now(TZ).date()
    rows = []
    day = datetime.fromtimestamp(start, TZ).date()
    while day <= min(today, datetime.fromtimestamp(end, TZ).date()):
        base = int(local_midnight(day).timestamp())
        for userid in sorted(userids):
            rule = rule_of(userid)
            cards = [ts - base for _, ts in punches_between({userid}, base, base + 86399)]
            rows.append({
                "base_info": {
                    "date": base, "record_type": 1, "name": DATA["names"].get(userid, ""), "acctid": userid,
                    "day_type": 0 if day.weekday() < 5 else 1,
                    "rule_info": {
                        "groupid": rule["groupid"], "groupname": rule["groupname"], "scheduleid": 0, "schedulename": "",
                        "checkintime": [{"work_sec": rule["work_sec"], "off_work_sec": rule["off_work_sec"]}] if rule["off_work_sec"] else [],
                    },
                },
                "summary_info": {
                    "checkin_count": len(cards), "regular_work_sec": 0, "standard_work_sec": 0,
                    "earliest_time": min(cards) if cards else 0, "lastest_time": max(cards) if cards else 0,
                },
                "exception_infos": [], "sp_items": [], "ot_info": {"ot_status": 0, "ot_duration": 0},
            })
        day += timedelta(days=1)
    return {"errcode": 0, "errmsg": "ok", "datas": rows}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def reply(self, payload: dict):
        raw = json.dumps(payload, ensure_ascii=False).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def handle_any(self):
        url = urlparse(self.path)
        query = parse_qs(url.query)
        length = int(self.headers.get("Content-Length") or 0)
        body = json.loads(self.rfile.read(length) or b"{}") if length else {}

        if url.path.startswith("/__mock/"):
            action = url.path.rsplit("/", 1)[1]
            if action == "fail":
                STATE["fail"] = {"errcode": int(query["errcode"][0]), "errmsg": query.get("errmsg", ["mock failure"])[0]}
            elif action == "clear":
                STATE["fail"] = None
            return self.reply({"fail": STATE["fail"], "calls": STATE["calls"]})

        api = url.path.split("/cgi-bin/", 1)[-1]
        STATE["calls"][api] = STATE["calls"].get(api, 0) + 1
        if STATE["fail"]:
            return self.reply(STATE["fail"])
        if api == "gettoken":
            return self.reply({"errcode": 0, "errmsg": "ok", "access_token": "mock-token", "expires_in": 7200})
        if api == "user/simplelist":
            return self.reply({"errcode": 0, "errmsg": "ok", "userlist": [
                {"userid": m["userid"], "name": m["name"], "department": [1]} for m in DATA["members"]]})
        if api == "checkin/getcheckindata":
            return self.reply(checkin_data(body))
        if api == "checkin/getcheckin_daydata":
            return self.reply(day_data(body))
        if api == "oa/getapprovalinfo":
            return self.reply(approval_numbers(body))
        if api == "oa/getapprovaldetail":
            return self.reply(approval_detail(body))
        return self.reply({"errcode": 40058, "errmsg": f"mock does not implement {api}"})

    do_GET = handle_any
    do_POST = handle_any


def load(path: str):
    raw = json.load(open(path, encoding="utf-8"))
    DATA["members"] = raw.get("members", [])
    DATA["member_ids"] = {m["userid"] for m in DATA["members"]}
    DATA["names"] = {m["userid"]: m.get("name", "") for m in DATA["members"]}
    DATA["rules"] = raw.get("rules", {})
    DATA["given"] = {}
    for item in raw.get("punches", []):
        moment = datetime.strptime(item["time"], "%Y-%m-%d %H:%M").replace(tzinfo=TZ)
        DATA["given"].setdefault(item["userid"], []).append((int(moment.timestamp()), moment.date()))
    DATA["approvals"] = {str(a["sp_no"]): a for a in raw.get("approvals", [])}
    DATA["synthesize_from"] = date.fromisoformat(raw["synthesize_from"]) if raw.get("synthesize_from") else None


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="企微接口的本机替身")
    parser.add_argument("--data", required=True)
    parser.add_argument("--port", type=int, default=18090)
    args = parser.parse_args()
    load(args.data)
    print(f"wecom mock: {len(DATA['members'])} members, {sum(len(v) for v in DATA['given'].values())} given punches, {len(DATA['approvals'])} approvals, listening on 127.0.0.1:{args.port}", flush=True)
    ThreadingHTTPServer(("127.0.0.1", args.port), Handler).serve_forever()
