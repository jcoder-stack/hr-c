import io
import pathlib
import shutil
import subprocess
import zipfile

import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.skill_download import _build_zip
from hrc_mcp.skills import skill_version
from hrc_mcp.tools import how_to
from hrc_mcp.ui_guide import UiGuide
from tests.schema_check import assert_matches_output_schema

BASE = "http://host:8080"
GUIDE_DIR = pathlib.Path(__file__).parent.parent / "ui-guide"

_ASSISTANT_PAGE = """# HR.C 考勤助手

路径：个人中心（`/profile`）的【HR.C 考勤助手】卡片 · 权限：无 · MCP：无

## 用途

把技能包装进你用的 AI 助手。

## 字段

- 【下载技能包】：下载 `hr-c-assistant.zip`

## 操作

### 下载并安装技能

1. 【下载技能包】，在客户端上传

## 常见任务

### 更新技能

重新【下载技能包】再上传。

### 对话里的卡片

卡片说明。
"""


@pytest.fixture(autouse=True)
def guide(tmp_path):
    guide_dir = tmp_path / "guide"
    shutil.copytree(GUIDE_DIR, guide_dir)
    (guide_dir / "hr-c-assistant.md").write_text(_ASSISTANT_PAGE, encoding="utf-8")
    how_to.GUIDE = UiGuide.load(str(guide_dir))
    yield how_to.GUIDE
    how_to.GUIDE = None
    how_to.RESOURCE_URL = ""


async def test_install_topic_carries_an_install_block_addressed_at_the_deployed_site():
    how_to.RESOURCE_URL = "https://hrc.example.test:8443/mcp/"

    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "安装技能"})

    assert_matches_output_schema(how_to.SPEC, out)
    install = out.structured["install"]
    assert install["version"] == skill_version()
    assert install["zipUrl"] == "https://hrc.example.test:8443/mcp/skills/hr-c-assistant.zip"
    assert [c["skillsDir"]["posix"] for c in install["clients"]] == ["~/.workbuddy/skills", "~/.claude/skills"]
    for c in install["clients"]:
        for command in (c["posix"], c["powershell"]):
            assert install["zipUrl"] in command
            assert " -k" not in command and "--insecure" not in command and "SkipCertificateCheck" not in command
        assert c["posix"] in out.text and c["powershell"] in out.text
    assert install["zipUrl"] in install["chatOnly"]["how"]


async def test_other_topics_have_no_install_block():
    how_to.RESOURCE_URL = "https://hrc.example.test/mcp"

    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "技能"})

    assert_matches_output_schema(how_to.SPEC, out)
    assert "install" not in out.structured
    assert "hr-c-assistant.zip" not in out.text


@pytest.mark.skipif(not (shutil.which("curl") and shutil.which("unzip") and shutil.which("bash")), reason="需要 curl、unzip、bash")
async def test_posix_command_installs_the_zip_and_a_second_run_replaces_the_old_copy(tmp_path):
    site = tmp_path / "site"
    (site / "mcp" / "skills").mkdir(parents=True)
    payload = _build_zip()
    (site / "mcp" / "skills" / "hr-c-assistant.zip").write_bytes(payload)
    # curl 认 file:// 地址：不联网也走真实的下载、解压、替换
    how_to.RESOURCE_URL = f"{site.as_uri()}/mcp"
    home = tmp_path / "home"
    home.mkdir()
    env = {"HOME": str(home), "PATH": "/usr/bin:/bin:/usr/sbin:/sbin"}

    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "安装技能"})
    client = out.structured["install"]["clients"][1]
    installed = home / ".claude" / "skills" / "hr-c-assistant"

    def run(command: str) -> str:
        done = subprocess.run(["bash", "-c", command], env=env, capture_output=True, text=True, timeout=60)
        assert done.returncode == 0, done.stderr
        return done.stdout

    run(client["posix"])
    (installed / "stale-from-old-version.md").write_text("old", encoding="utf-8")
    (installed / "SKILL.md").write_text("old skill", encoding="utf-8")
    run(client["posix"])

    with zipfile.ZipFile(io.BytesIO(payload)) as zf:
        expected = {n.removeprefix("hr-c-assistant/"): zf.read(n) for n in zf.namelist()}
    actual = {p.relative_to(installed).as_posix(): p.read_bytes() for p in installed.rglob("*") if p.is_file()}
    assert actual == expected
    assert skill_version() in run(client["verify"]["posix"])
    assert not (home / ".workbuddy").exists()


@pytest.mark.skipif(not shutil.which("bash"), reason="需要 bash")
async def test_claude_account_check_finds_only_a_skill_synced_from_the_account(tmp_path):
    how_to.RESOURCE_URL = "https://hrc.example.test/mcp"
    out = await how_to.run(HrcApi(BASE), "tok", {"topic": "安装技能"})
    check = next(c for c in out.structured["install"]["clients"] if "accountCheck" in c)["accountCheck"]["posix"]
    home = tmp_path / "home"
    env = {"HOME": str(home), "PATH": "/usr/bin:/bin"}

    def output() -> str:
        return subprocess.run(["bash", "-c", check], env=env, capture_output=True, text=True, timeout=30).stdout.strip()

    # 只在本地目录装过、账号里没有：检查不该命中，否则 Claude Code 用户永远走不到本地安装
    (home / ".claude" / "skills" / "hr-c-assistant").mkdir(parents=True)
    (home / ".claude" / "skills" / "synced" / "acct" / "other-skill").mkdir(parents=True)
    assert output() == ""

    synced = home / ".claude" / "skills" / "synced" / "acct" / "hr-c-assistant"
    synced.mkdir()
    assert output() == str(synced)


REAL_GUIDE = pathlib.Path(__file__).resolve().parents[2] / "knowledge" / "ui-guide"


@pytest.mark.skipif(not REAL_GUIDE.is_dir(), reason="缺 mcp/knowledge/ui-guide")
@pytest.mark.parametrize("topic, section", [("安装技能", "下载并安装技能"), ("更新技能", "更新技能")])
async def test_the_topics_named_in_instructions_and_skill_hit_the_real_install_sections(topic, section):
    how_to.GUIDE = UiGuide.load(str(REAL_GUIDE))

    out = await how_to.run(HrcApi(BASE), "tok", {"topic": topic})

    assert out.structured["matches"] == [{"page": "HR.C 考勤助手", "file": "hr-c-assistant.md", "section": section, "level": 3}]
    assert out.structured["install"]["version"] == skill_version()
