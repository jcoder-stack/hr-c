from hrc_mcp.upload_store import UploadEntry, UploadStore


def entry(expires_at=1000.0):
    return UploadEntry("u1", "HR 甲", None, "tok", "2026-09", expires_at)


def test_link_dies_at_its_own_deadline():
    now = [0.0]
    store = UploadStore(clock=lambda: now[0])
    t = store.issue(entry(expires_at=100.0))
    now[0] = 99.0
    assert store.peek(t) is not None
    now[0] = 100.0
    assert store.peek(t) is None


def test_a_used_link_remembers_its_task_for_its_owner_only():
    # 导入卡片被宿主重建后凭链接找回上传结果
    now = [1000.0]
    store = UploadStore(clock=lambda: now[0])
    t = store.issue(UploadEntry("u1", "HR 甲", None, "tok", "2026-09", 2000.0))
    store.consume(t, "task-1")
    assert store.peek(t) is None
    assert store.used_task(t, "u1") == "task-1" and store.used_task(t, "u2") is None
    now[0] += UploadStore.USED_KEEP_SECONDS + 1
    assert store.used_task(t, "u1") is None
