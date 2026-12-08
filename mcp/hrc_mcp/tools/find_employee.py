from datetime import datetime
from zoneinfo import ZoneInfo

from .. import labels
from ..backend import BackendError, HrcApi
from ..text import four_parts
from . import ToolOutcome, ToolSpec

STATUS = {0: "在职", 1: "离职", "Active": "在职", "Left": "离职"}
WECOM = {0, "WeCom"}
TENANT_TZ = ZoneInfo("Asia/Shanghai")

DESCRIPTION = (
    "按姓名或企微账号找人，返回账号、全部部门、当前考勤组及其来源（手工分配 / 花名册 / 标签规则 / 部门规则 / 默认组）、"
    "在职状态、所在标签。同名会返回全部候选并停下，不替你挑。"
    "不要用它回答「某月的考勤结果」「某天为什么这么判」「和企微的数字为什么不一样」——本工具只回答「这是谁、在哪、归哪个组」。"
    "问「为什么在这个组」用 hrc_describe_config（what=employee）。姓名不对（录错、改名、两人同名）不在对话里处理，也不要让 HR 改花名册里的姓名重导——花名册按姓名认人，改了名会被当成另一个人；请 HR 联系系统管理员。部门、入职日期以 HR 花名册为准，改花名册后重导那个月；重开已封账周期在 HR.C 界面；任何删除都不经对话。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "query": {"type": "string", "description": "姓名或企微账号，支持部分匹配"},
        "include_left": {"type": "boolean", "description": "是否连离职员工一起找，默认只找在职", "default": False},
    },
    "required": ["query"],
}

CANDIDATE_SCHEMA = {
    "type": "object",
    "properties": {
        "employeeId": {"type": "string"},
        "name": {"type": "string"},
        "account": {"type": ["string", "null"], "description": "企微账号"},
        "departments": {"type": "array", "items": {"type": "string"}, "description": "全部部门，按企微顺序，不含公司段"},
        "attendanceGroup": {"type": ["string", "null"]},
        "assignmentSource": {"type": ["string", "null"]},
        "status": {"type": "string"},
        "tags": {"type": "array", "items": {"type": "string"}},
        "accountBinding": {
            "type": ["object", "null"],
            "description": "企微账号是怎么绑上的；后端没给来源时为 null",
            "properties": {
                "source": {"type": "string", "description": "沿用 / 按姓名自动绑定 / 手工绑定"},
                "matchedName": {"type": ["string", "null"], "description": "自动绑定时企微里的名字"},
                "boundAt": {"type": ["string", "null"], "description": "绑定日期 YYYY-MM-DD"},
            },
        },
        "left": {"type": "boolean", "description": "未传 include_left 时，在职里没找到、回落到离职库存里命中的才有这个字段"},
    },
    "required": ["employeeId", "name", "departments", "status", "tags"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "query": {"type": "string"},
        "outcome": {"type": "string", "enum": ["found", "multiple", "none"]},
        "candidates": {"type": "array", "items": CANDIDATE_SCHEMA},
    },
    "required": ["query", "outcome", "candidates"],
}


def _account(employee: dict) -> str | None:
    for ext in employee.get("externalIds") or []:
        if ext.get("provider") in WECOM:
            return ext.get("value")
    return None


def _binding(employee: dict) -> dict | None:
    for ext in employee.get("externalIds") or []:
        if ext.get("provider") in WECOM:
            if ext.get("bindingSource") is None:
                return None
            bound_at = ext.get("boundAt")
            return {
                "source": labels.label("binding_source", ext["bindingSource"]),
                "matchedName": ext.get("matchedName"),
                "boundAt": bound_at[:10] if bound_at else None,
            }
    return None


def _binding_text(binding: dict | None) -> str:
    if not binding:
        return ""
    details = []
    if binding["boundAt"]:
        details.append(f"{binding['boundAt']} 绑定")
    # 沿用的账号是升级前就存在的，没有当时的企微名字可言
    if binding["matchedName"] and binding["source"] != labels.label("binding_source", 0):
        details.append(f"当时企微里的名字 {binding['matchedName']}")
    suffix = f"（{'，'.join(details)}）" if details else ""
    return f"企微账号来源：{binding['source']}{suffix}。"


def _departments(employee: dict) -> list[str]:
    # 路径首段是公司名，对 HR 是噪音；多部门全部保留，没有「主部门」这个概念
    return ["/".join(d.get("path", [])[1:]) for d in employee.get("departments") or []]


async def _describe(api: HrcApi, token: str, employee: dict, tags: dict[str, list[dict]]) -> dict:
    today = datetime.now(TENANT_TZ).date().isoformat()
    schedule = await api.resolve_schedule(token, employee["id"], today)
    group_name = None
    source = None
    if schedule and schedule.get("attendanceGroupId"):
        group_name = (await api.get_group(token, schedule["attendanceGroupId"]))["name"]
        source = labels.label("assignment_source", schedule["assignmentSource"]) if schedule.get("assignmentSource") is not None else None
    return {
        "employeeId": employee["id"],
        "name": employee["name"],
        "account": _account(employee),
        "accountBinding": _binding(employee),
        "departments": _departments(employee),
        "attendanceGroup": group_name,
        "assignmentSource": source,
        "status": STATUS.get(employee.get("status"), str(employee.get("status"))),
        "tags": [t["name"] for t in tags.get(employee["id"], [])],
    }


def _line(c: dict) -> str:
    group = f"{c['attendanceGroup']}（{c['assignmentSource']}）" if c["attendanceGroup"] else "今天没有生效的考勤组分配"
    return f"{c['name']} / {c['account'] or '无企微账号'} / {'；'.join(c['departments']) or '无部门'} / {group} / {c['status']}"


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = str(arguments.get("query", "")).strip()
    include_left_given = "include_left" in arguments
    include_left = bool(arguments.get("include_left", False))
    searched_left = False
    checked_left = include_left
    try:
        if include_left_given:
            employees = await api.list_employees(token, filter=query, status=None if include_left else 0)
            checked_left = include_left
        else:
            # 没说要不要连离职一起找：先只找在职，不追问；在职里没有再回落到离职库存，
            # 命中的标出来，不是让 HR 再问一遍「那离职的呢」
            employees = await api.list_employees(token, filter=query, status=0)
            checked_left = False
            if not employees:
                employees = await api.list_employees(token, filter=query, status=None)
                checked_left = True
                searched_left = bool(employees)
        # 账号是别人账号的子串时（如 zhangsan / zhangsan2）不该落到「多人」，精确账号命中直接锁定
        exact = [e for e in employees if _account(e) == query]
        employees = exact or employees
        tags = await api.tags_by_employees(token, [e["id"] for e in employees])
        candidates = [await _describe(api, token, e, tags) for e in employees]
        if searched_left:
            for c in candidates:
                c["left"] = True
    except BackendError as err:
        return ToolOutcome(text=f"查询没有完成：{err.message}", structured={"query": query, "outcome": "none", "candidates": []}, is_error=True)

    structured = {"query": query, "candidates": candidates, "searchedLeft": searched_left}
    if not candidates:
        structured["outcome"] = "none"
        return ToolOutcome(four_parts(
            f"你找的是「{query}」",
            "没有找到这个人。",
            "在职员工里按姓名与企微账号都查过。" + ("" if checked_left else "离职员工没有查（需要的话说一声）。"),
            "确认姓名写法，或改用企微账号；如果是新入职，先在【企微导入】导入最新的【HR 花名册】。",
        ), structured)

    if len(candidates) > 1:
        structured["outcome"] = "multiple"
        listing = "\n".join(f"  - {_line(c)}" for c in candidates)
        conclusion = (f"在职员工里没有「{query}」，以下是离职的：\n{listing}" if searched_left
                      else f"有 {len(candidates)} 个人对得上，我不替你挑：\n{listing}")
        return ToolOutcome(four_parts(
            f"你找的是「{query}」",
            conclusion,
            "按姓名或企微账号部分匹配。",
            "请告诉我是哪一位（说账号最准），我再继续。",
        ), structured)

    structured["outcome"] = "found"
    c = candidates[0]
    where = f"目前在「{c['attendanceGroup']}」，来源是{c['assignmentSource']}" if c["attendanceGroup"] else "今天没有生效的考勤组分配"
    header = f"{c['name']} / {c['account'] or '无企微账号'}" + ("（已离职）" if searched_left else "")
    conclusion = (f"在职员工里没有「{query}」，{where}；{c['status']}。" if searched_left else f"{where}；{c['status']}。")
    return ToolOutcome(four_parts(
        header,
        conclusion,
        f"部门：{'；'.join(c['departments']) or '无'}（按企微顺序，全部列出）。标签：{'、'.join(c['tags']) or '无'}。{_binding_text(c['accountBinding'])}",
        "要看此人某个月的结果或某天的判定，告诉我周期或日期。",
    ), structured)


SPEC = ToolSpec(
    name="hrc_find_employee",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Employees",
    handler=run,
)
