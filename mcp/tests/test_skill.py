import re

from hrc_mcp.server import TOOLS
from hrc_mcp.skills import SKILL_DIR, skill_files


def _frontmatter(text: str) -> dict[str, str]:
    block = text.split("---")[1]
    return dict(line.split(":", 1) for line in block.strip().splitlines() if ":" in line)


def test_frontmatter_name_matches_directory():
    meta = {k.strip(): v.strip() for k, v in _frontmatter((SKILL_DIR / "SKILL.md").read_text(encoding="utf-8")).items()}
    assert meta["name"] == "hr-c-assistant" == SKILL_DIR.name


def test_every_tool_named_in_the_skill_is_registered():
    registered = {spec.name for spec in TOOLS}
    named = {n for f in skill_files() for n in re.findall(r"hrc_[a-z_]+", f.read_text(encoding="utf-8"))}
    assert named - registered == set()


def test_references_links_and_files_agree():
    linked = set(re.findall(r"\(references/([^)]+\.md)\)", (SKILL_DIR / "SKILL.md").read_text(encoding="utf-8")))
    on_disk = {p.name for p in (SKILL_DIR / "references").glob("*.md")}
    assert linked == on_disk
