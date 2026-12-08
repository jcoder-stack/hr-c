import json
import sys
from datetime import datetime, timezone


def log(user: dict, tool: str, arguments: dict, ok: bool, elapsed_ms: int, error: str | None = None, key_id: str | None = None) -> None:
    """后端审计只知道「谁改了什么」，不知道是手点的还是 agent 调的；这里补上那一层，一行 JSON 进 docker logs。"""
    record = {
        "ts": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
        "user_id": user.get("id"),
        "user_name": user.get("name") or user.get("userName"),
        "key_id": key_id,
        "tool": tool,
        "arguments": arguments,
        "ok": ok,
        "elapsed_ms": elapsed_ms,
        "error": error,
    }
    sys.stdout.write(json.dumps(record, ensure_ascii=False) + "\n")
    sys.stdout.flush()
