from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes.resolve import ResolveError
from . import ToolOutcome, ToolSpec
from .describe import assignments, calendars, employee, groups, import_mappings, request_policies, rules, settings, shifts, tags
from .describe.common import CHAIN

# 加一种读法 = 这里加一项 + describe/ 下加一个模块；what 的枚举由这张表生成
READERS = {"shifts": shifts, "groups": groups, "tags": tags, "rules": rules, "employee": employee, "assignments": assignments,
           "settings": settings, "calendars": calendars, "request_policies": request_policies, "import_mappings": import_mappings}

DESCRIPTION = (
    "用业务语言读出现在的配置，按 what 选：shifts 班次、groups 考勤组、tags 标签、rules 分配规则、assignments 谁在哪个组（按组按来源计人数，手工分配带失效日期，并数出那天在职、有分配、没有分配各多少人；可用 department 只看一个部门）、"
    "settings 模块设置、calendars 节假日日历、request_policies 申请口径、import_mappings 企微请假类型映射；"
    "employee 回答「某个人为什么在这个考勤组」（按 " + CHAIN + " 说出命中的那一条）。没配的项照说「未设」。"
    "只读；要改用 hrc_preview_change。不要用它看考勤结果或异常。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "what": {"type": "string", "enum": list(READERS)},
    "query": {"type": "string", "description": "employee 时必填：姓名或企微账号；assignments 时为考勤组名；其它时为名字过滤"},
    "department": {"type": "string", "description": "只对 assignments 生效：部门名或完整路径，含下级部门；按每个人现在所在的部门算。给了就只盘点这个部门，并数出那天在职、有分配、没有分配各多少人；query 点名考勤组时只给这个组的人数，不给这三个数"},
    "date": {"type": "string", "description": "对 employee 与 assignments 生效，YYYY-MM-DD，不给就是今天。employee 时与 period 二选一，问过去某天为什么在这个组时给；assignments 时看那天谁在哪个组"},
    "period": {"type": "string", "description": "只对 employee 生效，周期编码 YYYY-MM，与 date 二选一，按日期段列出当期在哪些组。不给就是今天；问过去某天或某个月为什么在这个组时给"}},
    "required": ["what"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {"what": {"type": "string"}, "items": {"type": "array", "items": {"type": "object"}},
                 "outcome": {"type": "string"}, "group": {"type": ["string", "null"]}, "source": {"type": ["string", "null"]},
                 "rule": {"type": ["object", "null"]}, "conflict": {"type": "boolean"},
                 "date": {"type": "string"}, "scheduled": {"type": "boolean"}, "currentConfigGroup": {"type": ["string", "null"]}, "period": {"type": "string"},
                 "segments": {"type": "array", "items": {"type": "object"}}, "candidates": {"type": "array", "items": {"type": "object"}},
                 "manual": {"type": ["object", "null"]}, "roster": {"type": ["object", "null"]},
                 "people": {"type": "integer"}, "groups": {"type": "array", "items": {"type": "object"}}, "manualAssignments": {"type": "array", "items": {"type": "object"}},
                 "department": {"type": ["string", "null"]},
                 "headcount": {"type": ["object", "null"], "properties": {"employed": {"type": "integer"}, "assigned": {"type": "integer"}, "unassigned": {"type": "integer"}},
                               "required": ["employed", "assigned", "unassigned"]},
                 "coveredCount": {"type": "integer"}, "inactiveCount": {"type": ["integer", "null"]}, "defaultGroup": {"type": ["string", "null"]},
                 "settings": {"type": "object"}, "nextYear": {"type": "integer"}, "groupsOnDefault": {"type": "array", "items": {"type": ["string", "null"]}},
                 "withoutPolicy": {"type": "array", "items": {"type": "string"}}, "unmappedLeaveTypes": {"type": "array", "items": {"type": "string"}}}}


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    what = arguments.get("what")
    reader = READERS.get(what)
    if reader is None:
        return ToolOutcome(f"what 只能是 {'、'.join(READERS)}，收到的是「{what}」。", {"what": what, "outcome": "bad_input"}, is_error=True)
    try:
        return await reader.read(api, token, arguments)
    except Unauthorized:
        raise
    except Forbidden:
        return ToolOutcome(f"没有查看{reader.NOUN}的权限，请找管理员开通。", {"what": what, "outcome": "forbidden"}, is_error=True)
    except ResolveError as err:
        return ToolOutcome(str(err), {"what": what, "outcome": "bad_input"}, is_error=True)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", {"what": what, "outcome": "error"}, is_error=True)


SPEC = ToolSpec(name="hrc_describe_config", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA, permission="Attendance.Assignments", handler=run,
                any_of=("Attendance.Settings", "Attendance.RequestPolicies", "Attendance.HolidayCalendars", "Attendance.AttendanceGroups", "Attendance.Shifts"))
