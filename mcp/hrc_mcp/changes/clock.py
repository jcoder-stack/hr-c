def minutes(clock: str) -> int:
    """后端 TimeSpan（可带天数）换成相对当天零点的分钟数。"""
    days, dot, rest = clock.partition(".")
    if not dot:
        days, rest = "0", clock
    h, m = rest.split(":")[:2]
    return int(days) * 1440 + int(h) * 60 + int(m)


def at(total: int) -> str:
    """相对当天零点的分钟数写成时刻；超过一天写次日。"""
    days, rest = divmod(total, 1440)
    return f"{'次日 ' if days == 1 else ''}{rest // 60:02d}:{rest % 60:02d}"
