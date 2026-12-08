import type { JcStackAttendancePolicyShiftDto } from "@/api/models";
import { toDayTimeInput } from "@/components/attendance/time";

interface Clock {
  time: string;
  nextDay: boolean;
}

/** 网格格子与「改这天」里要用的班次摘要：格子只写上班时刻，弹层与抽屉再写全名和各段时段。 */
export interface RosterShift {
  id: string;
  name: string;
  /** 班次固定的分类色序号（1..8）；0 是还没分配。 */
  color: number;
  /** 固定班的第一段上班时刻；弹性班与自由打卡没有固定上班时刻，格子里改写类型。 */
  start: string | null;
  kind: "fixed" | "flex" | "free";
  segments: { start: Clock; end: Clock }[];
  /** 弹性班的到岗区间。 */
  arrive: { start: string; end: string } | null;
}

const SHIFT_KIND = { 0: "fixed", 1: "flex", 2: "free" } as const;

export function toRosterShift(dto: JcStackAttendancePolicyShiftDto): RosterShift {
  const kind = SHIFT_KIND[(dto.type ?? 0) as 0 | 1 | 2] ?? "fixed";
  const segments = [...(dto.segments ?? [])]
    .sort((a, b) => (a.index ?? 0) - (b.index ?? 0))
    .map((segment) => ({ start: toDayTimeInput(segment.start), end: toDayTimeInput(segment.end) }))
    .filter((segment) => segment.start.time !== "" && segment.end.time !== "");
  const first = segments[0]?.start;
  return {
    id: dto.id ?? "",
    name: dto.name || dto.code || dto.id || "",
    color: dto.colorIndex ?? 0,
    start: kind === "fixed" && first ? first.time : null,
    kind,
    segments: kind === "fixed" ? segments : [],
    arrive:
      kind === "flex" && dto.flexInStart && dto.flexInEnd
        ? { start: toDayTimeInput(dto.flexInStart).time, end: toDayTimeInput(dto.flexInEnd).time }
        : null,
  };
}
