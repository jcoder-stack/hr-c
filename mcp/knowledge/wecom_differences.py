"""与企微已知差异知识库（mcp/knowledge/external/wecom-differences.yaml）的解析与校验。MCP server 只用这一份解析器。yaml 只支持一个严格子集（见 yaml 文件头），不依赖 PyYAML。"""
import datetime, pathlib, re

FIELDS = ['id', 'metric', 'category', 'status', 'authority', 'direction', 'claim', 'ours', 'basis', 'example', 'caveat']
# 只针对特定日子的条目才写；取证工具靠它只在相关周期给出这条，其余条目不受影响。
OPTIONAL_FIELDS = ['dates']
METRICS = {'WorkMinutes', 'ScheduledDays', 'ActualAttendanceDays', 'LateMinutes', 'EarlyLeaveMinutes', 'AbsentMinutes',
           'MissingPunchCount', 'LeaveHours', 'OutingHours', 'BusinessTripDays', 'DayStatus', 'LateCount', 'EarlyLeaveCount'}
CATEGORIES = {'A': 'A 规则配置', 'B': 'B 设计口径', 'C': 'C 代码缺陷', '企微': '企微侧问题', '数据': '数据'}
STATUSES = {'生效', '已修复'}
AUTHORITIES = {'ours': '我们', 'wecom': '企微', 'data': '先补数据'}
METRIC_NAMES = {'WorkMinutes': '实际工作时长', 'ScheduledDays': '应出勤', 'ActualAttendanceDays': '实际出勤', 'LateMinutes': '迟到',
                'EarlyLeaveMinutes': '早退', 'AbsentMinutes': '旷工', 'MissingPunchCount': '缺卡', 'LeaveHours': '请假时长',
                'OutingHours': '外出时长', 'BusinessTripDays': '出差天数', 'DayStatus': '当天结果', 'LateCount': '迟到次数',
                'EarlyLeaveCount': '早退次数', 'LateDays': '迟到天数', 'EarlyLeaveDays': '早退天数', 'MakeupCount': '补卡次数',
                'LeaveHours:Annual': '年假', 'LeaveHours:Personal': '事假', 'LeaveHours:CompensatoryTime': '调休假',
                'LeaveHours:WorkInjury': '工伤假', 'LeaveHours:Sick': '病假', 'LeaveHours:Marriage': '婚假',
                'LeaveHours:Maternity': '产假', 'LeaveHours:Paternity': '陪产假', 'LeaveHours:Bereavement': '丧假'}
# 次数指标沿用分钟指标的条目：现有条目改变的是算不算迟到 / 早退，次数随之同向变化。
# 只影响分钟、不影响次数的新条目，要单列指标，不要挂在分钟指标上。
SHARED_ENTRIES = {'LateCount': 'LateMinutes', 'EarlyLeaveCount': 'EarlyLeaveMinutes',
                  'LateDays': 'LateMinutes', 'EarlyLeaveDays': 'EarlyLeaveMinutes',
                  **{f'LeaveHours:{t}': 'LeaveHours' for t in ('Annual', 'Personal', 'CompensatoryTime', 'WorkInjury', 'Sick',
                                                              'Marriage', 'Maternity', 'Paternity', 'Bereavement')}}


def parse_dates(value: str) -> list[tuple[str, str]]:
    """解析 dates 字段：条目之间用「、」，区间用「～」，单日起止相同。格式不对直接退出，不静默忽略。"""
    spans = []
    for part in value.split('、'):
        ends = [x.strip() for x in part.split('～')]
        if len(ends) > 2 or not all(re.fullmatch(r'\d{4}-\d{2}-\d{2}', x) for x in ends):
            raise ValueError(value)
        try:
            start, end = (datetime.date.fromisoformat(x) for x in (ends[0], ends[-1]))
        except ValueError:
            raise ValueError(value) from None
        if start > end:
            raise ValueError(value)
        spans.append((ends[0], ends[-1]))
    return spans


def parse(text, source: str = "wecom-differences.yaml"):
    entries, current = [], None
    for no, raw in enumerate(text.splitlines(), 1):
        line = raw.rstrip()
        if not line or line.lstrip().startswith('#'):
            continue
        m = re.match(r'^- id: (\S+)$', line)
        if m:
            current = {'id': m.group(1)}
            entries.append(current)
            continue
        m = re.match(r'^  ([a-z]+): (.+)$', line)
        if not m or current is None:
            raise SystemExit(f'{source}:{no}: 不在支持的格式里：{raw!r}')
        key, value = m.groups()
        if key not in FIELDS + OPTIONAL_FIELDS:
            raise SystemExit(f'{source}:{no}: 未知字段 {key}')
        if key in current:
            raise SystemExit(f'{source}:{no}: {current["id"]} 的 {key} 重复')
        current[key] = value.strip()
    return entries


def validate(entries):
    seen = set()
    for e in entries:
        missing = [f for f in FIELDS if f not in e]
        if missing:
            raise SystemExit(f'{e["id"]} 缺字段：{", ".join(missing)}')
        if e['id'] in seen:
            raise SystemExit(f'id 重复：{e["id"]}')
        seen.add(e['id'])
        if 'dates' in e:
            try:
                parse_dates(e['dates'])
            except ValueError:
                raise SystemExit(f'{e["id"]} 的 dates 写法不对：{e["dates"]!r}') from None
        for key, allowed in (('metric', METRICS), ('category', CATEGORIES), ('status', STATUSES), ('authority', AUTHORITIES)):
            if e[key] not in allowed:
                raise SystemExit(f'{e["id"]} 的 {key} 取值 {e[key]!r} 不在 {sorted(allowed)} 里')


def load(path) -> list[dict]:
    """读文件、解析、校验，三步一起做：MCP 启动时不该拿到没校验过的条目。"""
    text = pathlib.Path(path).read_text(encoding="utf-8")
    entries = parse(text, source=pathlib.Path(path).name)
    validate(entries)
    return entries
