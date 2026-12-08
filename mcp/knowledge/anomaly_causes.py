"""异常候选原因库（mcp/knowledge/internal/anomaly-causes.yaml）的解析与校验，MCP server 按路径装载这一份，不得再写第二个解析器。
格式与 wecom-differences.yaml 同一个严格子集：每条以「- id:」开头，其余字段各占一行「  键: 值」，值是单行文本；不依赖 PyYAML。"""
import pathlib, re

FIELDS = ['id', 'name', 'looks', 'against', 'verify', 'fix', 'related']


def parse(text, source: str = "anomaly-causes.yaml"):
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
        if key not in FIELDS:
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
        if not re.fullmatch(r'C\d+', e['id']):
            raise SystemExit(f'{e["id"]} 不是 C 编号')
        if e['id'] in seen:
            raise SystemExit(f'id 重复：{e["id"]}')
        seen.add(e['id'])


def load(path) -> list[dict]:
    """读、解析、校验一起做：MCP 启动时不该拿到没校验过的条目。"""
    text = pathlib.Path(path).read_text(encoding="utf-8")
    entries = parse(text, source=pathlib.Path(path).name)
    validate(entries)
    return entries
