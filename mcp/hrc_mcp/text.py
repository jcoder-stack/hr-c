def four_parts(echo: str, conclusion: str, basis: str, next_step: str) -> str:
    """人话固定四段，结论在数据之前：模型先看到结论再看到数字，才不会自己编解释。"""
    return f"① 回显 {echo}\n② 结论 {conclusion}\n③ 依据 {basis}\n④ 下一步 {next_step}"


CONFIRM_HINT = ("看过、判定成立的日子，HR 同意后可用 hrc_preview_change 的 correction_confirm 标成确认无误"
                "（一次一个人，整个周期或指定日期，不改数字）。")
