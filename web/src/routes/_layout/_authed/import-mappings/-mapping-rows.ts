import type { JcStackAttendanceRequestLeaveType } from "@/api/models";

/** `leaveType` 是 LeaveType 的字符串值，空串表示还没选。 */
export interface MappingRow {
  text: string;
  leaveType: string;
}

/** 新加的一行不预选假别：企微原文对应哪个假别只能由 HR 判断。 */
export const EMPTY_MAPPING_ROW: MappingRow = { text: "", leaveType: "" };

/**
 * 原文为空的行视为没填、保存时丢弃；原文已填但没选假别的行不能静默丢弃，
 * 否则 HR 以为配上了，导入时这个类型却被跳过。返回这类行的下标，由页面拦下保存。
 */
export function toLeaveTypeMap(rows: readonly MappingRow[]): {
  map: Record<string, JcStackAttendanceRequestLeaveType>;
  missingLeaveType: number[];
} {
  const map: Record<string, JcStackAttendanceRequestLeaveType> = {};
  const missingLeaveType: number[] = [];
  rows.forEach((row, index) => {
    const text = row.text.trim();
    if (!text) return;
    if (row.leaveType === "") {
      missingLeaveType.push(index);
      return;
    }
    map[text] = Number(row.leaveType) as JcStackAttendanceRequestLeaveType;
  });
  return { map, missingLeaveType };
}
