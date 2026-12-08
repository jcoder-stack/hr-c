"""企微月报一行与 HR.C 周期汇总一行的逐列比对：纯函数，不打后端、不存状态。
列表、取值口径、不比的列都登记在本文件；已知差异的匹配与核算方式的判定复用 explain_metric_gap，不另起规则。"""
import re
from dataclasses import dataclass, field
from decimal import ROUND_HALF_UP, Decimal
from typing import Callable

from .knowledge import KnowledgeBase, strip_codes
from .labels import label
from .tools.explain_metric_gap import _match, mode_verdict

# 技术上限：一次调用最多比对的人数，更多由调用方分批
MAX_PEOPLE_PER_CALL = 100

Getter = Callable[[dict, "int | None", "int | None"], "float | None"]


@dataclass(frozen=True)
class Column:
    key: str  # 企微表头去掉括号里的单位
    unit: str  # 企微这一格的单位：天 / 小时 / 分钟 / 次
    kb_key: str  # 知识库指标键
    punch_based: bool  # 全勤推定的人不看打卡，打卡类列没有可比性
    ours: Getter | None
    leave_zh: str | None = None  # 假别列：对应 labels.leave_type 的中文名
    day_based: bool = False  # 企微按天计、要折小时比
    display_decimals: int = 0  # 企微这一列的显示格式固定的小数位（技术常量，不是业务容差）


def _minutes_of(field_name: str, divisor: int = 1) -> Getter:
    return lambda s, _l, _e: (s.get(field_name) or 0) / divisor


def _plain(field_name: str) -> Getter:
    return lambda s, _l, _e: s.get(field_name) or 0


def _scheduled_without_holidays(s: dict, _l, _e):
    # 企微的应出勤不含法定假与调休（算出勤）的天，只算在职的日子，也照个人实际排班；系统多计的这几部分先去掉再比
    return ((s.get("scheduledDays") or 0) - (s.get("publicHolidayDays") or 0) - (s.get("notEmployedDays") or 0)
            - (s.get("scheduleAdjustmentDays") or 0) - (s.get("paidRestDays") or 0))


def _late_days(s: dict, late_days: int | None, _early: int | None):
    return late_days if late_days is not None else (0 if not s.get("lateMinutes") else None)


def _early_days(s: dict, _late: int | None, early_days: int | None):
    return early_days if early_days is not None else (0 if not s.get("earlyLeaveMinutes") else None)


def _leave_column(zh: str, english: str, unit: str) -> Column:
    # 假别列的我们的值由 leaveByType 按假别汇总，不走通用取值函数
    return Column(zh, unit, f"LeaveHours:{english}", False, None, leave_zh=zh, day_based=unit == "天", display_decimals=1)


COLUMNS: tuple[Column, ...] = (
    Column("应出勤天数", "天", "ScheduledDays", False, _scheduled_without_holidays),
    Column("实际出勤天数", "天", "ActualAttendanceDays", True, _plain("actualWorkDays")),
    Column("实际工作时长", "小时", "WorkMinutes", True, _minutes_of("totalWorkMinutes", 60)),
    Column("迟到次数", "次", "LateDays", True, _late_days),
    Column("迟到时长", "分钟", "LateMinutes", True, _plain("lateMinutes")),
    Column("早退次数", "次", "EarlyLeaveDays", True, _early_days),
    Column("早退时长", "分钟", "EarlyLeaveMinutes", True, _plain("earlyLeaveMinutes")),
    Column("旷工时长", "分钟", "AbsentMinutes", True, _plain("absentMinutes")),
    Column("缺卡次数", "次", "MissingPunchCount", True,
           lambda s, _l, _e: (s.get("missingCheckInCount") or 0) + (s.get("missingCheckOutCount") or 0)),
    Column("补卡次数", "次", "MakeupCount", True, _plain("makeupCount")),
    Column("外出", "小时", "OutingHours", False, _minutes_of("outingMinutes", 60), display_decimals=1),
    Column("出差", "天", "BusinessTripDays", False, _plain("businessTripDays"), day_based=True, display_decimals=1),
    _leave_column("年假", "Annual", "小时"),
    _leave_column("事假", "Personal", "小时"),
    _leave_column("调休假", "CompensatoryTime", "小时"),
    _leave_column("工伤假", "WorkInjury", "小时"),
    _leave_column("病假", "Sick", "天"),
    _leave_column("婚假", "Marriage", "天"),
    _leave_column("产假", "Maternity", "天"),
    _leave_column("陪产假", "Paternity", "天"),
    _leave_column("丧假", "Bereavement", "天"),
)
_BY_KEY = {c.key: c for c in COLUMNS}

# 不比的列：口径依赖企微自己的判定、或 HR.C 没有这个概念；传了只计数，不报错
NOT_COMPARED = frozenset({"休息天数", "正常天数", "异常天数", "标准工作时长", "异常合计", "旷工次数", "地点异常", "设备异常",
                          "审批打卡次数", "外勤次数"})

_IDENTITY = {"account": "account", "账号": "account", "企微账号": "account",
             "name": "name", "姓名": "name", "department": "department", "部门": "department", "所在部门": "department"}
# 月报里的身份类列，HR.C 不比也不算「认不出」：规则、职务、工号
_IGNORED_IDENTITY = frozenset({"所属规则", "职务", "工号"})


_UNIT_SUFFIX = re.compile(r"\s*[(（][^()（）]*[)）]\s*$")
_DAY_COLUMN = re.compile(r"^(\d{1,2})(?:[号日]|\s.*)?$", re.S)


def _base_key(key: str) -> str:
    """企微表头有时带单位后缀，如「迟到次数(次)」；匹配前去掉。"""
    return _UNIT_SUFFIX.sub("", key).strip()


def _is_not_compared(key: str) -> bool:
    day = _DAY_COLUMN.match(key)
    return key in NOT_COMPARED or "加班" in key or bool(day and 1 <= int(day.group(1)) <= 31)


@dataclass
class Cell:
    text: str  # 月报原样，回显给 HR 回原表核对
    value: float | None  # 空格为 None；读不成数字也是 None（valid=False）
    decimals: int
    empty: bool
    valid: bool = True


@dataclass
class ParsedPerson:
    account: str | None
    name: str | None
    department: str | None
    cells: dict[str, Cell] = field(default_factory=dict)
    not_compared: list[str] = field(default_factory=list)
    unknown: list[str] = field(default_factory=list)


def parse_cell(raw) -> Cell:
    if raw is None or isinstance(raw, bool):
        return Cell("", None, 0, True)
    text = str(raw).strip()
    if text in ("", "--"):
        return Cell("", None, 0, True)
    try:
        value = float(text.replace(",", ""))
    except ValueError:
        return Cell(text, None, 0, False, valid=False)
    decimals = len(text.split(".", 1)[1]) if "." in text and "e" not in text.lower() else 0
    return Cell(text, value, decimals, False)


def parse_person(raw: dict) -> ParsedPerson:
    identity: dict[str, str | None] = {"account": None, "name": None, "department": None}
    person = ParsedPerson(None, None, None)
    for key, value in raw.items():
        key = _base_key(str(key).strip())
        if key in _IDENTITY:
            text = None if value is None else str(value).strip()
            identity[_IDENTITY[key]] = text or None
        elif key in _IGNORED_IDENTITY:
            continue
        elif key in _BY_KEY:
            person.cells[key] = parse_cell(value)
        elif _is_not_compared(key):
            person.not_compared.append(key)
        else:
            person.unknown.append(key)
    person.account, person.name, person.department = identity["account"], identity["name"], identity["department"]
    return person


def round_to(ours: float, decimals: int) -> float:
    return float(Decimal(repr(float(ours))).quantize(Decimal(1).scaleb(-decimals), rounding=ROUND_HALF_UP))


def column_precision(people: list[ParsedPerson]) -> dict[str, int]:
    """每列的显示精度 = max(企微这一列的显示格式小数位, 本批非空格子里最多的小数位)：整列统一显示，个别格子「1」只是整数值恰好没有小数；
    病假等列企微固定显示一位，整批都是整数时也不能把半天抹平。"""
    precision: dict[str, int] = {key: _BY_KEY[key].display_decimals for person in people for key in person.cells}
    for person in people:
        for key, cell in person.cells.items():
            if cell.valid and not cell.empty:
                precision[key] = max(precision.get(key, 0), cell.decimals)
    return precision


@dataclass(frozen=True)
class DayLeave:
    status: str  # agree / differ / cannot_convert
    their_hours: float | None
    our_hours: float


def day_leave_hours(their_days: float, our_minutes: float, our_days: float) -> DayLeave:
    """企微按天计的假折成小时比：按我们这类假每天平均的班次时长折算，天数相同时两边小时必然一致；我们没有这类假就没法折。"""
    our_hours = our_minutes / 60
    if their_days == our_days:
        return DayLeave("agree", their_days * (our_hours / our_days) if our_days else 0.0, our_hours)
    if not our_days:
        return DayLeave("cannot_convert", None, our_hours)
    return DayLeave("differ", their_days * our_hours / our_days, our_hours)


@dataclass
class ColumnResult:
    key: str
    status: str  # agree / differ / not_compared_settlement / need_day_facts / unreadable
    unit: str
    theirs_text: str = ""
    theirs: float | None = None
    ours: float | None = None  # 已按企微小数位取整
    direction: str | None = None
    known: list[dict] = field(default_factory=list)  # 已知差异：id / authority / category
    line: str = ""
    their_hours: float | None = None
    our_hours: float | None = None
    says: str | None = None


@dataclass
class PersonResult:
    account: str | None
    name: str | None
    department: str | None
    settlement_mode: str
    columns: list[ColumnResult]
    not_compared_columns: list[str]
    unknown_columns: list[str]

    @property
    def fully_excluded(self) -> bool:
        return self.settlement_mode == "人工核算"


def num(value: float) -> str:
    return f"{value:.2f}".rstrip("0").rstrip(".")


def _leave_totals(summary: dict, zh: str) -> tuple[float, float]:
    minutes = days = 0.0
    for item in summary.get("leaveByType") or []:
        if label("leave_type", item.get("leaveType")) == zh:
            minutes += item.get("minutes") or 0
            days += item.get("days") or 0
    return minutes, days


def _known(kb: KnowledgeBase, kb_key: str, direction: str) -> list[dict]:
    explains, _contradicts, _fixed, _referenced = _match(kb.for_metric(kb_key), direction)
    return [{"id": e["id"], "authority": e["authority"], "category": e["category"], "claim": strip_codes(e["claim"])} for e in explains]


def _compare_column(col: Column, cell: Cell, summary: dict, late_days: int | None, early_days: int | None,
                    kb: KnowledgeBase, decimals: int) -> ColumnResult:
    if not cell.valid:
        return ColumnResult(col.key, "unreadable", col.unit, cell.text, says=f"{col.key}：企微这一格「{cell.text}」不是数字，没法比")
    theirs = cell.value or 0.0
    shown = cell.text or "空"
    leave_minutes = our_days = None
    if col.leave_zh:
        leave_minutes, our_days = _leave_totals(summary, col.leave_zh)
        ours_raw = our_days if col.day_based else leave_minutes / 60
    else:
        ours_raw = col.ours(summary, late_days, early_days)
    if ours_raw is None:
        return ColumnResult(col.key, "need_day_facts", col.unit, cell.text, theirs, says=f"{col.key}：缺逐日数据，没法按天数比")
    # 空格是 0，按我们的原值精确比；有数的格子按本列的显示精度取整
    ours = ours_raw if cell.empty else round_to(ours_raw, decimals)
    direction = "一致" if ours == theirs else "系统高" if ours > theirs else "系统低"
    result = ColumnResult(col.key, "agree" if direction == "一致" else "differ", col.unit, cell.text, theirs, ours, direction)
    if col.leave_zh and col.day_based:
        conv = day_leave_hours(theirs, leave_minutes, our_days)
        result.their_hours, result.our_hours = conv.their_hours, conv.our_hours
    elif col.key == "出差":
        trip_minutes = summary.get("businessTripMinutes") or 0
        conv = day_leave_hours(theirs, trip_minutes, ours_raw)
        result.their_hours, result.our_hours = conv.their_hours, conv.our_hours
    else:
        conv = None
    if result.status == "agree":
        return result
    result.known = _known(kb, col.kb_key, direction)
    if conv is not None and conv.status == "cannot_convert":
        none_word = "这类假" if col.leave_zh else "出差记录"
        result.line = f"{col.key}：企微 {shown} 天，我们没有{none_word}，没法折算"
    elif conv is not None:
        result.line = (f"{col.key}：企微 {shown} 天（≈ {num(conv.their_hours)} 小时），"
                       f"我们 {num(ours_raw)} 天（{num(conv.our_hours)} 小时）")
    else:
        result.line = f"{col.key}：企微 {shown} {col.unit}，我们 {num(ours)} {col.unit}"
    return result


def compare_person(parsed: ParsedPerson, summary: dict, late_days: int | None, early_days: int | None,
                   knowledge: KnowledgeBase, precision: dict[str, int] | None = None) -> PersonResult:
    """逐列比对一个人。迟到 / 早退天数由调用方从逐日数据数出来；传 None 表示没取，只有我们的迟到 / 早退分钟为 0 时才当 0 天。
    precision 是本批每列的显示精度（column_precision），缺省按整数。"""
    precision = precision or {}
    mode = label("settlement_mode", summary.get("settlementMode"))
    columns: list[ColumnResult] = []
    for key, cell in parsed.cells.items():
        col = _BY_KEY[key]
        verdict, says = mode_verdict(mode, col.punch_based)
        if verdict == "not_comparable":
            columns.append(ColumnResult(key, "not_compared_settlement", col.unit, cell.text, says=says))
        else:
            columns.append(_compare_column(col, cell, summary, late_days, early_days, knowledge, max(col.display_decimals, precision.get(key, 0))))
    return PersonResult(parsed.account, parsed.name, parsed.department, mode, columns,
                        list(parsed.not_compared), list(parsed.unknown))
