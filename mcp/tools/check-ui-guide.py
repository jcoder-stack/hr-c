#!/usr/bin/env python3
"""检查 mcp/knowledge/ui-guide/ 的操作手册与界面文案一致。

用法：
  python3 mcp/tools/check-ui-guide.py                   # 前端取本仓库的 web/
  python3 mcp/tools/check-ui-guide.py --web <前端目录>  # 前端在别处

两项检查，任一不过退出码 1：
- 每个【…】里的文字都能在前端 zh-Hans 词条（src/**/*-messages.json）或后端 Attendance 资源的 zh-Hans 词条里找到原文
- 每页有 `# 标题` 与固定的二级标题（用途 / 字段 / 操作 / 常见任务），顺序不乱
"""
import json, pathlib, re, sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
GUIDE = ROOT / 'mcp' / 'knowledge' / 'ui-guide'
BACKEND = ROOT / 'JcStack.Attendance' / 'src' / 'JcStack.Attendance.Domain.Shared' / 'Localization' / 'Attendance' / 'zh-Hans.json'
SECTIONS = ['用途', '字段', '操作', '常见任务']
UI_TEXT = re.compile(r'【([^【】]+)】')


def strings(node):
    if isinstance(node, str):
        yield node
    elif isinstance(node, dict):
        for value in node.values():
            yield from strings(value)


def ui_texts(web):
    src = web / 'src'
    files = [f for f in src.rglob('*-messages.json') if 'node_modules' not in f.parts]
    if not files:
        raise SystemExit(f'{src} 下没有 *-messages.json：用 --web 指定前端目录')
    texts = set()
    for f in files:
        texts.update(strings(json.loads(f.read_text(encoding='utf-8')).get('zh-Hans', {})))
    texts.update(json.loads(BACKEND.read_text(encoding='utf-8-sig'))['texts'].values())
    return texts


def check_page(path, texts):
    errors = []
    lines = path.read_text(encoding='utf-8').splitlines()
    if not lines or not lines[0].startswith('# '):
        errors.append(f'{path.name}:1: 第一行必须是「# 页面名」')
    found = [line[3:].strip() for line in lines if line.startswith('## ')]
    if found != SECTIONS:
        errors.append(f'{path.name}: 二级标题应为 {" / ".join(SECTIONS)}，实际是 {" / ".join(found) or "（无）"}')
    for no, line in enumerate(lines, 1):
        for text in UI_TEXT.findall(line):
            if text not in texts:
                errors.append(f'{path.name}:{no}: 界面上没有【{text}】')
    return errors


def main(argv):
    web = ROOT / 'web'
    if '--web' in argv:
        web = pathlib.Path(argv[argv.index('--web') + 1]).resolve()
    texts = ui_texts(web)
    pages = sorted(GUIDE.glob('*.md'))
    errors = [e for page in pages for e in check_page(page, texts)]
    for e in errors:
        print(e)
    print(f'{len(pages)} 页，{len(errors)} 处不一致')
    return 1 if errors else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
