import shlex

from ..backend import HrcApi
from ..bulk import site_url
from ..skills import skill_version
from ..text import four_parts
from ..ui_guide import UiGuide, section_category
from . import ToolOutcome, ToolSpec

DESCRIPTION = (
    "回答「这个怎么配」「这个输入框是什么意思」「保存后为什么弹了个框」时先调它，返回操作手册对应章节的原文与来源；"
    "要知道某个组或班次现在配的值，另调 hrc_describe_config；手册不含任何业务参数的具体数值。"
)
INPUT_SCHEMA = {"type": "object", "properties": {"topic": {"type": "string", "description": "页面名、路由、字段名、操作名或常见任务名；不传则给目录"}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "outcome": {"type": "string"}, "topic": {"type": "string"},
    "matches": {"type": "array", "items": {"type": "object"}},
    "text": {"type": ["string", "null"]},
    "index": {"type": ["array", "null"], "items": {"type": "object"}},
    "suggestions": {"type": "array", "items": {"type": "object"}, "description": "没命中时最接近的几页，格式同 index"},
    "install": {"type": ["object", "null"], "description": "只在命中安装或更新技能那两节时有：version（当前技能版本）、zipUrl（技能包地址）、"
                "clients（能执行命令的客户端，每项 client、skillsDir（posix / windows）、posix（macOS / Linux 安装命令）、powershell（Windows 安装命令）、"
                "verify（posix / powershell 核对命令，读出已装技能的版本行）、accountCheck（只 Claude 有：posix / powershell / rule，查 Claude 账号里是否已有该技能，有就更新账号那份））、chatOnly（不能执行命令的客户端：clients、how、prompt（HR 拖入技能包后发给助手的话））",
                "properties": {
                    "version": {"type": "string"}, "zipUrl": {"type": "string"},
                    "clients": {"type": "array", "items": {"type": "object"}},
                    "chatOnly": {"type": "object"},
                }},
}}

# server.build_app 启动时装载真实手册后赋值；装不到手册直接让启动失败，不带着空手册跑
GUIDE: UiGuide | None = None

_NEXT_STEP_FOR_LISTING = "说页面名、任务名或字段名，我给你那一节的原文；要知道某个组 / 班次现在配的值，用 hrc_describe_config。"
# 技术上限：没命中时只给几页让 HR 认，整份目录留给不带 topic 的调用
_CLOSEST = 3

# server.build_app 启动时赋值：技能包地址跟着部署的站点走，不写死主机
RESOURCE_URL = ""

_SKILL = "hr-c-assistant"
_INSTALL_PAGE = "hr-c-assistant.md"
_INSTALL_SECTIONS = ("下载并安装技能", "更新技能")
# 能执行命令、从本地目录读技能的客户端：技能目录名（相对用户主目录）
_COMMAND_CLIENTS = (
    ("WorkBuddy", ".workbuddy/skills"),
    ("Claude Code / Claude 桌面版 Code 标签页", ".claude/skills"),
)
# Claude 账号里的技能会同步到这个目录下的 <账号>/<技能名>；本地目录再装一份会出现两份同名技能，旧的账号那份也没更新
_CLAUDE_SYNCED = ".claude/skills/synced"
_CHAT_ONLY = ("Claude 桌面版聊天", "Cowork", "claude.ai 网页")


def _ps_quote(value: str) -> str:
    return "'" + value.replace("'", "''") + "'"


def _client_install(client: str, skills_dir: str, zip_url: str) -> dict:
    """命令只用系统自带工具、不跳过证书校验；先下载解压到临时目录，成功了才删旧目录换新，下载失败不会把已装的技能删掉。"""
    win_dir = skills_dir.replace("/", "\\")
    posix = (f'd="$HOME/{skills_dir}"; t="$(mktemp -d)" && curl -fsSL {shlex.quote(zip_url)} -o "$t/s.zip" '
             f'&& unzip -q "$t/s.zip" -d "$t" && mkdir -p "$d" && rm -rf "$d/{_SKILL}" && mv "$t/{_SKILL}" "$d/" && rm -rf "$t"')
    # 包在脚本块里：Stop 只在这条命令里生效，不改 HR 终端会话的设置
    powershell = ("& { $ErrorActionPreference = 'Stop'; "
                  f"$d = Join-Path $env:USERPROFILE '{win_dir}'; "
                  "$t = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString()); "
                  "New-Item -ItemType Directory -Path $t | Out-Null; "
                  f"Invoke-WebRequest -UseBasicParsing -Uri {_ps_quote(zip_url)} -OutFile (Join-Path $t 's.zip'); "
                  "Expand-Archive -Path (Join-Path $t 's.zip') -DestinationPath $t -Force; "
                  "New-Item -ItemType Directory -Force -Path $d | Out-Null; "
                  f"Remove-Item -Recurse -Force (Join-Path $d '{_SKILL}') -ErrorAction SilentlyContinue; "
                  f"Move-Item (Join-Path $t '{_SKILL}') $d; "
                  "Remove-Item -Recurse -Force $t }")
    entry = {
        "client": client,
        "skillsDir": {"posix": f"~/{skills_dir}", "windows": f"%USERPROFILE%\\{win_dir}"},
        "posix": posix,
        "powershell": powershell,
        "verify": {
            "posix": f'grep -m1 "Skill version" "$HOME/{skills_dir}/{_SKILL}/SKILL.md"',
            "powershell": f"Select-String -Path (Join-Path $env:USERPROFILE '{win_dir}\\{_SKILL}\\SKILL.md') -Pattern 'Skill version' | Select-Object -First 1",
        },
    }
    if skills_dir == ".claude/skills":
        entry["accountCheck"] = _claude_account_check()
    return entry


def _claude_account_check() -> dict:
    """有输出 = Claude 账号里已有这个技能：应更新账号那份（各端跟着同步），不在本地另装一份。"""
    win_synced = _CLAUDE_SYNCED.replace("/", "\\")
    return {
        "posix": f'ls -d "$HOME"/{_CLAUDE_SYNCED}/*/{_SKILL} 2>/dev/null',
        "powershell": (f"Get-ChildItem -Directory (Join-Path $env:USERPROFILE '{win_synced}') -ErrorAction SilentlyContinue | "
                       f"ForEach-Object {{ Join-Path $_.FullName '{_SKILL}' }} | Where-Object {{ Test-Path $_ }}"),
        "rule": ("先跑这条检查。有输出：这个技能来自 Claude 账号，不要用本地安装命令（会多出一份同名技能，账号里的旧版也没更新），"
                 "改按下面 Claude 聊天的办法更新账号里那份，Claude Code 会自动同步到新版；如果本地目录也已有一份，经 HR 同意后删掉本地那份。"
                 "没有输出：账号里没有这个技能，用本地安装命令。"),
    }


def _install() -> dict:
    zip_url = f"{site_url(RESOURCE_URL)}/mcp/skills/{_SKILL}.zip"
    return {
        "version": skill_version(),
        "zipUrl": zip_url,
        "clients": [_client_install(client, skills_dir, zip_url) for client, skills_dir in _COMMAND_CLIENTS],
        "chatOnly": {
            "clients": list(_CHAT_ONLY),
            "how": (f"这些客户端的代码沙箱连不到 HR.C，请 HR 自己下载技能包（{zip_url}，或个人中心【HR.C 考勤助手】卡片的【下载技能包】），"
                    "把 zip 拖进对话并发送下面这段话；助手输出 hr-c-assistant.skill 后，HR 点文件卡片上的保存（已装过时显示 Update）按钮，"
                    "整个技能目录会存进 Claude 账号并同步到各端。需要在设置里开着代码执行；不行时按上面手册原文在设置里上传。"),
            "prompt": ("这是 HR.C 考勤助手的技能包，请把它原样装成我的技能：不要改写任何内容，用命令把 zip 里的 hr-c-assistant 目录"
                       "打包成 hr-c-assistant.skill 发给我；不要用只能保存 SKILL.md 的保存技能工具，否则 references 会丢。"),
        },
    }


def _install_text(install: dict) -> str:
    lines = [
        f"安装块：当前技能版本 {install['version']}，技能包地址 {install['zipUrl']}",
        "不知道 HR 用哪个客户端、哪个系统时先问，不替 HR 猜；命令要 HR 同意后再执行；装完要新开一个对话，技能才会加载。",
    ]
    for c in install["clients"]:
        lines += [
            "",
            f"{c['client']}（技能目录 {c['skillsDir']['posix']}，Windows 为 {c['skillsDir']['windows']}）：",
            *([f"先查 Claude 账号里有没有这个技能：{c['accountCheck']['rule']}\n```sh\n{c['accountCheck']['posix']}\n```\n```powershell\n{c['accountCheck']['powershell']}\n```"]
              if "accountCheck" in c else []),
            f"macOS / Linux：\n```sh\n{c['posix']}\n```",
            f"Windows PowerShell：\n```powershell\n{c['powershell']}\n```",
            f"核对（应读出版本 {install['version']}）：\n```sh\n{c['verify']['posix']}\n```\n```powershell\n{c['verify']['powershell']}\n```",
        ]
    chat = install["chatOnly"]
    lines += ["", f"{'、'.join(chat['clients'])}（不能执行命令）：{chat['how']}", f"> {chat['prompt']}"]
    return "\n".join(lines)


def _is_install_section(page, section) -> bool:
    return page.file == _INSTALL_PAGE and section.title in _INSTALL_SECTIONS


def _index_line(item: dict) -> str:
    return f"【{item['title']}】（{item['route']}）：{item['purpose']}；常见任务：{'、'.join(item['tasks'])}"


def _match_line(page, section) -> str:
    if section is None:
        return f"【{page.title}】"
    return f"【{page.title}】→ {section_category(page, section)} → {section.title}"


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    guide = GUIDE
    topic = (arguments.get("topic") or "").strip()

    if not topic:
        index = guide.index()
        listing = "\n".join(_index_line(item) for item in index)
        text = four_parts("操作手册目录", f"共 {len(index)} 页", listing, _NEXT_STEP_FOR_LISTING)
        return ToolOutcome(text, {"outcome": "index", "topic": topic, "matches": [], "text": None, "index": index})

    matches = guide.find(topic)
    echo = f"你问的是「{topic}」"

    if len(matches) == 0:
        by_title = {item["title"]: item for item in guide.index()}
        suggestions = [by_title[p.title] for p in guide.closest(topic, _CLOSEST)]
        listing = "\n".join(_index_line(item) for item in suggestions) if suggestions else "手册里没有和这几个字沾边的页面。"
        nxt = "换个说法再问，或说上面某页的页面名；不带 topic 再调一次就是完整目录。"
        conclusion = f"没有「{topic}」这一节" + ("，最接近的是这几页：" if suggestions else "")
        return ToolOutcome(four_parts(echo, conclusion, listing, nxt),
                           {"outcome": "none", "topic": topic, "matches": [], "text": None, "index": None, "suggestions": suggestions})

    if len(matches) > 1:
        listing = "\n".join(_match_line(p, s) for p, s in matches)
        structured_matches = [
            {"page": p.title, "file": p.file, "section": s.title if s else None, "level": s.level if s else None}
            for p, s in matches
        ]
        text = four_parts(echo, f"「{topic}」命中多处，请选一个：", listing, "把话说得更具体一点：完整的页面名、任务名或字段名。")
        return ToolOutcome(text, {"outcome": "multiple", "topic": topic, "matches": structured_matches, "text": None, "index": None})

    page, section = matches[0]
    if section is None:
        purpose = page.sections["用途"].text
        actions = "、".join(s.title for s in page.subsections.get("操作", []))
        tasks = "、".join(s.title for s in page.subsections.get("常见任务", []))
        basis = f"操作：{actions}；常见任务：{tasks}"
        text = four_parts(echo, purpose, basis, f"来源：mcp/knowledge/ui-guide/{page.file}；具体某个任务或字段再问一句。")
        matched = [{"page": page.title, "file": page.file, "section": None, "level": None}]
        return ToolOutcome(text, {"outcome": "page", "topic": topic, "matches": matched, "text": purpose, "index": None})

    heading = section_category(page, section)
    basis = f"所在页：【{page.title}】→ {heading}"
    matched = [{"page": page.title, "file": page.file, "section": section.title, "level": section.level}]
    structured = {"outcome": "section", "topic": topic, "matches": matched, "text": section.text, "index": None}
    if _is_install_section(page, section):
        install = _install()
        nxt = f"来源：mcp/knowledge/ui-guide/{page.file}；能执行命令的客户端按下面的安装块装，不能执行的按手册上传。"
        text = four_parts(echo, section.text, basis, nxt) + "\n\n" + _install_text(install)
        return ToolOutcome(text, {**structured, "install": install})
    text = four_parts(echo, section.text, basis, f"来源：mcp/knowledge/ui-guide/{page.file}；当前值用 hrc_describe_config 读。")
    return ToolOutcome(text, structured)


SPEC = ToolSpec(name="hrc_how_to", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Employees", handler=run)
