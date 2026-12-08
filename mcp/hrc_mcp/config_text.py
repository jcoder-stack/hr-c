def hm(t: str | None) -> str:
    """TimeSpan 字符串转 HH:mm；跨零点的 "1.01:30:00"（天数.时:分:秒）写成「次日 01:30」。"""
    text = t or ""
    days, dot, clock = text.partition(".")
    if dot and days.isdigit() and ":" in clock:
        n = int(days)
        if n:
            return f"{'次日' if n == 1 else f'第 {n + 1} 天'} {clock[:5]}"
        return clock[:5]
    return text[:5]


def ladder(grace, step) -> str:
    # 没配置就是没有这条规则，不替业务方补数
    if grace is None and step is None:
        return "未设"
    return f"宽限 {grace} 分钟" + (f"，超出后按 {step} 分钟一档折算旷工" if step else "，超出后按分钟折算旷工")
