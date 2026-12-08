import hashlib
from pathlib import Path

SKILL_DIR = Path(__file__).parent / "hr-c-assistant"


def skill_files(root: Path = SKILL_DIR) -> list[Path]:
    """技能目录下所有文件，按相对路径排序，排除隐藏文件。"""
    return sorted(
        (p for p in root.rglob("*") if p.is_file() and not any(part.startswith(".") for part in p.relative_to(root).parts)),
        key=lambda p: p.relative_to(root).as_posix(),
    )


def skill_version(root: Path = SKILL_DIR) -> str:
    """技能版本 = 源文件「相对路径 + 内容」的摘要前 8 位：文件改了版本自然变，镜像升级但技能没变时不让 HR 重装。"""
    digest = hashlib.sha256()
    for path in skill_files(root):
        digest.update(path.relative_to(root).as_posix().encode("utf-8") + b"\0")
        content = path.read_bytes()
        digest.update(len(content).to_bytes(8, "big") + content)
    return digest.hexdigest()[:8]
