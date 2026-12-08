import re

import pytest

from hrc_mcp.apps import bulk_html, calendar_html


@pytest.mark.parametrize("html", [calendar_html(), bulk_html()], ids=["calendar", "bulk-import"])
def test_pages_are_self_contained_and_send_message_content_as_an_array(html):
    assert "http://" not in html and "https://" not in html
    assert "src=" not in html
    scripts = re.findall(r"<script\b[^>]*>", html, flags=re.IGNORECASE)
    assert len(scripts) == 1 and "src" not in scripts[0].lower()
    # 宿主要求 content 是数组，传对象会被静默拒绝
    assert re.search(r'"ui/message".{0,200}?content:\s*\[\s*\{', html, flags=re.DOTALL)


def test_bulk_import_card_can_only_read_progress_or_start_the_import_through_the_preview():
    # 卡片能改的只有「开始导入」，而且照对话里的流程先预览拿令牌再提交
    html = bulk_html()
    assert set(re.findall(r'"(hrc_\w+)"', html)) == {"hrc_bulk_import", "hrc_preview_change", "hrc_apply_change"}
    assert re.findall(r'change_kind: "(\w+)"', html) == ["bulk_import_start"]
    assert re.search(r'preview_token: ps\.previewToken', html)
