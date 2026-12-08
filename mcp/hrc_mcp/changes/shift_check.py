"""班次的保存前校验：后端的影响预览不校验取值，新建也没有预览，不先挡就要等 HR 同意之后才被拒。口径同后端 Shift。"""
from ..backend import BackendError
from ..labels import label
from . import resolve
from .clock import minutes as _m


def _bounds(body: dict) -> tuple[int, int] | None:
    """首段上班与末段下班；弹性班取弹性起与最晚下班；自由打卡没有。"""
    kind = label("shift_type", body["type"])
    if kind == "固定班":
        return min(_m(s["start"]) for s in body["segments"]), max(_m(s["end"]) for s in body["segments"])
    if kind == "弹性班":
        rest = _m(body["lunchEnd"]) - _m(body["lunchStart"]) if body.get("lunchStart") and body.get("lunchEnd") else 0
        return _m(body["flexInStart"]), _m(body["flexInEnd"]) + body["workDurationMinutes"] + rest
    return None


def _check_segments(segments: list[dict]) -> None:
    if not segments:
        raise resolve.ResolveError("固定班至少要一个打卡段（start/end）")
    last = None
    for s in segments:
        start, end = _m(s["start"]), _m(s["end"])
        if end <= start:
            raise resolve.ResolveError("打卡段的下班要晚于上班；过了零点写「次日HH:mm」")
        if last is not None and start < last:
            raise resolve.ResolveError("打卡段要按先后给，且不能重叠")
        last = end


def _check_rest(body: dict, bounds: tuple[int, int] | None) -> None:
    start, end = body.get("lunchStart"), body.get("lunchEnd")
    if bool(start) != bool(end):
        raise resolve.ResolveError("午休开始与结束要一起给，或者都不给")
    if not start:
        return
    if bounds is None:
        raise resolve.ResolveError("自由打卡没有午休")
    if _m(end) <= _m(start):
        raise resolve.ResolveError("午休结束要晚于开始")
    if _m(start) < bounds[0] or _m(end) > bounds[1]:
        raise resolve.ResolveError("午休要落在上下班时间之内；夜班过了零点的午休写「次日HH:mm」")


def _check_breaks(body: dict, kind: str) -> None:
    breaks = body.get("restBreaks") or []
    if breaks and kind != "固定班":
        raise resolve.ResolveError(f"{kind}不能配班内休息，只有固定班可以")
    last = None
    for b in breaks:
        start, end = _m(b["start"]), _m(b["end"])
        if end <= start:
            raise resolve.ResolveError("班内休息的结束要晚于开始；过了零点写「次日HH:mm」")
        if not any(_m(s["start"]) < start and end < _m(s["end"]) for s in body["segments"]):
            raise resolve.ResolveError("班内休息要整段落在一个打卡段里面，不能贴着上下班时刻，也不能落在段与段之间；打卡段改了要一起改 rest_breaks")
        if last is not None and start < last:
            raise resolve.ResolveError("几段班内休息不能重叠")
        if body.get("lunchStart") and body.get("lunchEnd") and start < _m(body["lunchEnd"]) and end > _m(body["lunchStart"]):
            raise resolve.ResolveError("班内休息不能和午休重叠")
        last = end


def _check_window(body: dict, bounds: tuple[int, int] | None) -> None:
    start, end = body.get("punchWindowStart"), body.get("punchWindowEnd")
    if bool(start) != bool(end):
        raise resolve.ResolveError("打卡窗口的最早与最晚要一起给，或者都不给")
    if start:
        a, b = _m(start), _m(end)
        if b <= a or b - a > 1440:
            raise resolve.ResolveError("打卡窗口的最晚要晚于最早，且总长不超过 24 小时；过了零点写「次日HH:mm」")
        if bounds and (a > bounds[0] or b < bounds[1]):
            raise resolve.ResolveError("打卡窗口要盖住整个班次：最早不晚于上班，最晚不早于下班")
    overtime = body.get("overtimeStartTime")
    if overtime and bounds and _m(overtime) < bounds[0]:
        raise resolve.ResolveError("加班起算时刻不能早于上班时刻，否则正班会算成加班；过了零点写「次日HH:mm」")
    if overtime and end and _m(overtime) > _m(end):
        raise resolve.ResolveError("加班起算时刻不能晚于打卡窗口的最晚时刻，否则永远不会有卡能触及")


async def check(api, token, body: dict) -> None:
    kind = label("shift_type", body["type"])
    if kind == "固定班":
        _check_segments(body.get("segments") or [])
    if kind == "弹性班":
        if not body.get("flexInStart") or not body.get("flexInEnd") or body.get("workDurationMinutes") is None:
            raise resolve.ResolveError("弹性班要给弹性到岗区间（flex_in_start / flex_in_end）和净工时（work_duration_minutes）")
        if body.get("requiredPunchCount") not in (2, 4):
            raise resolve.ResolveError("弹性班要给每天打几次卡（required_punch_count），只能是 2 或 4，由 HR 定")
        if _m(body["flexInEnd"]) <= _m(body["flexInStart"]):
            raise resolve.ResolveError("弹性到岗的止要晚于起")
    if kind == "自由打卡" and (body.get("segments") or body.get("flexInStart") or body.get("flexInEnd") or body.get("workDurationMinutes") is not None
                               or body.get("requiredPunchCount") is not None):
        raise resolve.ResolveError("自由打卡没有打卡段、弹性区间、净工时与打卡次数")
    bounds = _bounds(body)
    _check_rest(body, bounds)
    _check_breaks(body, kind)
    _check_window(body, bounds)
    await _check_long_day(api, token, body, kind)


async def _check_long_day(api, token, body: dict, kind: str) -> None:
    if kind == "自由打卡" or body.get("lunchStart") or body.get("restBreaks") or len(body.get("segments") or []) > 1:
        return
    net = body["workDurationMinutes"] if kind == "弹性班" else _m(body["segments"][0]["end"]) - _m(body["segments"][0]["start"])
    try:
        standard = (await api.get_settings(token))["standardWorkdayMinutes"]
    except BackendError:
        return  # 读不到设置的账号仍可改班次，由后端把关
    if net > standard:
        raise resolve.ResolveError(f"这个班净工时 {net} 分钟，超过一个标准工作日（{standard} 分钟）却没有休息时段，保存会被拒；"
                                   "请问 HR 中间几点休息（lunch_start / lunch_end，次日写「次日HH:mm」），或者分成几个打卡段")
