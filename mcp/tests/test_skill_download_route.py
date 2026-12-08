import io
import shutil
import zipfile

from hrc_mcp.skill_download import _build_zip, version_line
from hrc_mcp.skills import SKILL_DIR, skill_files, skill_version
from tests.test_server import make_client


def test_skill_zip_is_public_and_rooted_at_skill_directory(settings, rsa_key):
    with make_client(settings, rsa_key) as client:
        r = client.get("/mcp/skills/hr-c-assistant.zip")
        assert r.status_code == 200
        assert r.headers["content-type"] == "application/zip"
        assert r.headers["content-disposition"] == 'attachment; filename="hr-c-assistant.zip"'
        with zipfile.ZipFile(io.BytesIO(r.content)) as zf:
            names = zf.namelist()
            assert names == sorted([
                "hr-c-assistant/SKILL.md",
                "hr-c-assistant/references/s1-person-day.md",
                "hr-c-assistant/references/s10-anomaly-diagnosis.md",
                "hr-c-assistant/references/s11-group-setup.md",
                "hr-c-assistant/references/s2-appeals.md",
                "hr-c-assistant/references/s3-month-end.md",
                "hr-c-assistant/references/s4-import-config-export.md",
                "hr-c-assistant/references/s5-wecom-reconcile.md",
                "hr-c-assistant/references/s6-staff-changes.md",
                "hr-c-assistant/references/s7-weekly-check.md",
                "hr-c-assistant/references/s9-handover.md",
            ])
        assert client.get("/mcp/skills/hr-c-assistant.zip").content == r.content


def _zip_files(payload: bytes) -> dict[str, bytes]:
    with zipfile.ZipFile(io.BytesIO(payload)) as zf:
        return {n.removeprefix("hr-c-assistant/"): zf.read(n) for n in zf.namelist()}


def test_zip_adds_only_a_version_line_under_the_first_heading_of_skill_md():
    files = _zip_files(_build_zip())
    source = {p.relative_to(SKILL_DIR).as_posix(): p.read_bytes() for p in skill_files()}

    assert files.keys() == source.keys()
    assert {k: v for k, v in files.items() if k != "SKILL.md"} == {k: v for k, v in source.items() if k != "SKILL.md"}
    src_lines = source["SKILL.md"].decode("utf-8").split("\n")
    zip_lines = files["SKILL.md"].decode("utf-8").split("\n")
    frontmatter_end = src_lines.index("---", 1)
    heading = next(i for i, line in enumerate(src_lines) if i > frontmatter_end and line.startswith("# "))
    assert zip_lines == src_lines[:heading + 1] + ["", version_line(skill_version())] + src_lines[heading + 1:]
    assert b"Skill version" not in source["SKILL.md"]


def test_version_depends_only_on_source_files(tmp_path):
    copy = tmp_path / "hr-c-assistant"
    shutil.copytree(SKILL_DIR, copy)
    before = skill_version(copy)

    assert skill_version(copy) == before == skill_version()
    _build_zip(copy)
    assert skill_version(copy) == before

    reference = sorted((copy / "references").glob("*.md"))[0]
    reference.write_bytes(reference.read_bytes() + b"\n")
    after = skill_version(copy)
    assert after != before
    assert version_line(after).encode("utf-8") in _zip_files(_build_zip(copy))["SKILL.md"]
