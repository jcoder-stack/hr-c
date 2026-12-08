/** 后端 ScheduleDecidedBy 里与「按打卡匹配班次」有关的取值。 */
export const MATCH_DECIDED_BY = {
  MatchedByPunch: 4,
  MatchedByRequest: 5,
  MatchPending: 6,
  MatchedByDefault: 7,
} as const;

export type ShiftMatchNote = "byPunch" | "byRequest" | "byDefault" | "pendingFuture" | "pendingPast";

export const SHIFT_MATCH_NOTE_KEYS: Record<ShiftMatchNote, string> = {
  byPunch: "App::ShiftMatch:ByPunch",
  byRequest: "App::ShiftMatch:ByRequest",
  byDefault: "App::ShiftMatch:ByDefault",
  pendingFuture: "App::ShiftMatch:PendingFuture",
  pendingPast: "App::ShiftMatch:PendingPast",
};

/**
 * 排班格旁的班次来源注记；不是匹配来的班次返回 null。
 * 没有卡的天按日期分两种说法：今天及以后的人还可能来打卡（「按打卡定」），
 * 过去的日子没卡也没单据，按默认班次判了。日期都是 "yyyy-MM-dd"，直接比字符串。
 */
export function shiftMatchNote(
  decidedBy: number | null | undefined,
  date: string,
  today: string,
): ShiftMatchNote | null {
  switch (decidedBy) {
    case MATCH_DECIDED_BY.MatchedByPunch:
      return "byPunch";
    case MATCH_DECIDED_BY.MatchedByRequest:
      return "byRequest";
    case MATCH_DECIDED_BY.MatchedByDefault:
      return "byDefault";
    case MATCH_DECIDED_BY.MatchPending:
      return date.slice(0, 10) >= today ? "pendingFuture" : "pendingPast";
    default:
      return null;
  }
}

/** 今天及以后还没卡的天，排班行上挂的默认班次只是占位：显示时用注记代替班次名，免得被读成已经排定。
 *  过去没卡的天已按默认班次判，照常写班次名带注记。 */
export function isPendingNote(note: ShiftMatchNote | null): boolean {
  return note === "pendingFuture";
}
