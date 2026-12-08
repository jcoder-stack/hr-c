"""UI 操作手册（mcp/knowledge/ui-guide/*.md）的装载与检索。手册原文随镜像 COPY 进来，本模块只按固定结构切片，
不改写、不生成任何文字——HR 在屏幕上看到的【】原样传回。"""
import dataclasses
import pathlib
import re

_HEADING = re.compile(r"^(#{1,6})\s+(.+?)\s*$")
_ROUTE = re.compile(r"`(/[^`]*)`")
_UI_LINE = "- 界面："
_LABEL = re.compile(r"\s*(→)?\s*【([^】]*)】")
# 字段名后面紧跟的是这些标点或行尾；跟着「为」「页」「对话框」之类的字时，那串【】是条件或所在位置
_LABEL_END = "，；。（："
REQUIRED_SECTIONS = ("用途", "字段", "操作", "常见任务")
# 技术阈值：近似页要沾上 topic 里至少 2 个不同的字、且超过一半；只沾一个字（「保」在「保存」里）的不算接近。
# 问句里的虚字（怎么、如何……）手册标题里到处都有，不参与计分
_CLOSE_MIN_CHARS = 2
_CLOSE_MIN_SHARE = 0.5
_FILLER = set("怎么样如何什哪吗呢的了")


class UiGuideError(Exception):
    """手册装载失败：目录不存在、没有 md 文件，或某页凑不齐四个固定的二级标题。进程不该带着解析不全的手册跑，
    调用方应让启动失败而不是悄悄漏答。"""


@dataclasses.dataclass
class Section:
    title: str
    level: int
    text: str  # 标题行本身 + 其后原文，直到下一个同级或更高级标题之前，原样保留
    aliases: tuple[str, ...] = ()  # 「界面：」行开头那串【】的最后一级，即 HR 在屏幕上看到的字段名


@dataclasses.dataclass
class Page:
    file: str
    title: str
    route: str | None
    meta: str  # 第 3 行原文：路径 / 权限 / MCP
    sections: dict[str, Section]  # 二级：用途 / 字段 / 操作 / 常见任务
    subsections: dict[str, list[Section]]  # 二级标题 → 其下三级小节，保持文档里的原始顺序

    def purpose_first_sentence(self) -> str:
        body = "\n".join(self.sections["用途"].text.splitlines()[1:]).strip()
        end = body.find("。")
        return body[: end + 1] if end >= 0 else body


def section_category(page: Page, section: Section) -> str:
    """给定命中的三级小节，反查它挂在哪个二级标题下（工具措辞要说「所在页 → 二级」）。"""
    for heading, subs in page.subsections.items():
        if section in subs:
            return heading
    raise ValueError(f"{section.title} 不属于 {page.title} 的任何二级标题")


def _headings(lines: list[str]) -> list[tuple[int, str, int]]:
    """只跟踪一到三级标题：手册没有更深的层级，跟踪更深反而会把真正的三级小节切碎。"""
    result = []
    for i, line in enumerate(lines):
        m = _HEADING.match(line)
        if m and len(m.group(1)) <= 3:
            result.append((len(m.group(1)), m.group(2), i))
    return result


def _section_end(headings: list[tuple[int, str, int]], idx: int, total_lines: int) -> int:
    level = headings[idx][0]
    for level_j, _title_j, line_j in headings[idx + 1:]:
        if level_j <= level:
            return line_j
    return total_lines


def _ui_labels(text: str) -> tuple[str, ...]:
    """「界面：」行以【分组】→【字段名】开头时取箭头后的最后一级；几个【】并排（一节讲几个字段）时都算。
    行内后面的【】是下拉项、提示文字，不是这一节的名字，所以只看开头连着的那一串，且这串后面要紧跟标点或行尾。"""
    line = next((l for l in text.splitlines() if l.startswith(_UI_LINE)), None)
    if line is None:
        return ()
    rest, chain = line[len(_UI_LINE):], []
    while (m := _LABEL.match(rest)) and (chain or not m.group(1)):
        chain.append((bool(m.group(1)), m.group(2)))
        rest = rest[m.end():]
    rest = rest.lstrip()
    if not chain or (rest and rest[0] not in _LABEL_END):
        return ()
    last_arrow = max((i for i, (arrow, _) in enumerate(chain) if arrow), default=0)
    return tuple(label for _, label in chain[last_arrow:])


def _slice(lines: list[str], start: int, end: int) -> str:
    segment = lines[start:end]
    while segment and segment[-1] == "":
        segment.pop()
    return "\n".join(segment)


def _parse_page(path: pathlib.Path) -> Page:
    lines = path.read_text(encoding="utf-8").splitlines()
    headings = _headings(lines)
    if not headings or headings[0][0] != 1:
        raise UiGuideError(f"{path.name} 缺少一级标题（页面名）")
    title = headings[0][1]
    meta = lines[2] if len(lines) > 2 else ""
    route_match = _ROUTE.search(meta)
    route = route_match.group(1) if route_match else None

    sections: dict[str, Section] = {}
    subsections: dict[str, list[Section]] = {}
    for i, (level, sec_title, line_idx) in enumerate(headings):
        if level != 2:
            continue
        end = _section_end(headings, i, len(lines))
        sections[sec_title] = Section(title=sec_title, level=2, text=_slice(lines, line_idx, end))
        subs: list[Section] = []
        for j in range(i + 1, len(headings)):
            sub_level, sub_title, sub_idx = headings[j]
            if sub_idx >= end:
                break
            if sub_level != 3:
                continue
            sub_end = _section_end(headings, j, len(lines))
            sub_text = _slice(lines, sub_idx, sub_end)
            subs.append(Section(title=sub_title, level=3, text=sub_text, aliases=_ui_labels(sub_text)))
        subsections[sec_title] = subs

    missing = [s for s in REQUIRED_SECTIONS if s not in sections]
    if missing:
        raise UiGuideError(f"{path.name} 缺少二级标题：{'、'.join(missing)}")

    return Page(file=path.name, title=title, route=route, meta=meta, sections=sections, subsections=subsections)


@dataclasses.dataclass
class UiGuide:
    pages: list[Page]

    @classmethod
    def load(cls, directory: str) -> "UiGuide":
        dir_path = pathlib.Path(directory)
        if not dir_path.is_dir():
            raise UiGuideError(f"操作手册目录不存在：{dir_path}")
        files = sorted(dir_path.glob("*.md"))
        if not files:
            raise UiGuideError(f"操作手册目录没有 markdown 文件：{dir_path}")
        return cls(pages=[_parse_page(f) for f in files])

    def index(self) -> list[dict]:
        return [
            {
                "title": p.title,
                "route": p.route,
                "purpose": p.purpose_first_sentence(),
                "tasks": [s.title for s in p.subsections.get("常见任务", [])],
            }
            for p in self.pages
        ]

    def closest(self, topic: str, limit: int) -> list[Page]:
        """没命中时给的近似页：按 topic 里有几个字出现在页面名、三级标题与界面字段名里排序，同分按页面顺序；沾得不够多的不给。
        二级标题每页都一样（用途 / 字段 / 操作 / 常见任务），算进来只会让每页都沾边。"""
        chars = {c for c in topic if not c.isspace() and c not in _FILLER}
        scored = []
        for order, p in enumerate(self.pages):
            words = p.title + "".join(s.title + "".join(s.aliases) for subs in p.subsections.values() for s in subs)
            score = sum(1 for c in chars if c in words)
            if score >= _CLOSE_MIN_CHARS and score > len(chars) * _CLOSE_MIN_SHARE:
                scored.append((-score, order, p))
        return [p for _, _, p in sorted(scored, key=lambda x: x[:2])[:limit]]

    def find(self, topic: str) -> list[tuple[Page, Section | None]]:
        """匹配顺序：页面名精确 → 路由精确 → 三级标题精确（常见任务 > 操作 > 字段）→ 界面字段名精确 → 页面名包含 → 路由 / 三级标题 / 界面字段名包含
        （这一批合并返回，不再按类别互相短路）。任何一步只要有命中就在那一步止步，返回该步全部命中。
        页面名包含单独占一步：问「排班」时只想要【排班表】这一页，不该把页面里随便一个提到「排班」的三级小节全部搭进来。
        HR 照屏幕说的往往是字段名（【入职日豁免】）而不是手册的小节标题（入职当天不判异常），所以字段名也要能直达。"""
        topic = topic.strip()
        if topic.startswith("【") and topic.endswith("】") and topic.count("【") == 1:
            topic = topic[1:-1].strip()
        if not topic:
            return []

        exact_page = [(p, None) for p in self.pages if p.title == topic]
        if exact_page:
            return exact_page

        exact_route = [(p, None) for p in self.pages if p.route == topic]
        if exact_route:
            return exact_route

        for category in ("常见任务", "操作", "字段"):
            hits = [(p, s) for p in self.pages for s in p.subsections.get(category, []) if s.title == topic]
            if hits:
                return hits

        for category in ("常见任务", "操作", "字段"):
            hits = [(p, s) for p in self.pages for s in p.subsections.get(category, []) if topic in s.aliases]
            if hits:
                return hits

        title_hits = [(p, None) for p in self.pages if topic in p.title]
        if title_hits:
            return title_hits

        contains: list[tuple[Page, Section | None]] = []
        seen: set[tuple[str, str | None]] = set()

        def add(page: Page, section: Section | None) -> None:
            key = (page.file, section.title if section else None)
            if key not in seen:
                seen.add(key)
                contains.append((page, section))

        for p in self.pages:
            if p.route and topic in p.route:
                add(p, None)
        for category in ("常见任务", "操作", "字段"):
            for p in self.pages:
                for s in p.subsections.get(category, []):
                    if topic in s.title or any(topic in a for a in s.aliases):
                        add(p, s)
        return contains
