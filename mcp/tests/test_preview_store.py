from hrc_mcp.preview_store import PreviewStore


def test_token_is_one_shot():
    store = PreviewStore(ttl_seconds=600)
    tok = store.issue("tag_add_employees", {"tagId": "t"}, {"employees": 1})
    assert store.take(tok).payload == {"tagId": "t"}
    assert store.take(tok) is None


def test_expired_token_is_gone(monkeypatch):
    import hrc_mcp.preview_store as ps
    store = PreviewStore(ttl_seconds=1)
    tok = store.issue("k", {}, {})
    real_monotonic = ps.time.monotonic
    monkeypatch.setattr(ps.time, "monotonic", lambda: real_monotonic() + 5)
    assert store.take(tok) is None
