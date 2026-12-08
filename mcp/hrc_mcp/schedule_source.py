"""某人每天的排班由什么决定：例外排班（排班覆盖）定的天不看节假日日历，也不看考勤组作息，查日类型、班次时要先知道这一点。"""
import httpx

from .backend import BackendError, HrcApi, Unauthorized
from .labels import label

OVERRIDES = {label("schedule_decided_by", 0), label("schedule_decided_by", 1)}
CLERK_SCHEDULE = "以文员为准排上的班"
OVERRIDE_NOTE = "例外排班定的天不看节假日日历与考勤组作息"


async def schedule_sources(api: HrcApi, token: str, employee_id: str, date_from: str, date_to: str) -> dict[str, str] | None:
    """{日期: 排班来源}；没生成排班的日子没有键。没取到（无权限、后端出错）时为 None，调用方照常出其余内容。"""
    try:
        rows = await api.list_schedules(token, employee_id, date_from, date_to)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        return None
    return {str(r.get("date"))[:10]: label("schedule_decided_by", r["decidedBy"]) for r in rows if r.get("decidedBy") is not None}


async def clerk_scheduled(api: HrcApi, token: str, employee_id: str, date: str, correction_id: str | None) -> bool:
    """这天的上班是不是「以文员为准」顺手排上的：员工覆盖记着生成它的纠正。没取到（无权限、后端出错）按不是处理。"""
    if not correction_id:
        return False
    try:
        rows = await api.list_employee_schedule_overrides(token, employee_id, date)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        return False
    return any(r.get("correctionId") == correction_id for r in rows)
