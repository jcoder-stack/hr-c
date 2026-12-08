import { useLocalization } from "@jcoder-stack/abp-react/react";
import { type Status, StatusBadge } from "@/components/abp/table/status-badge";
import { useAttendanceGroupLabels, useDepartmentOptions } from "@/components/attendance/lookups";
import {
  ASSIGNMENT_SOURCE,
  ASSIGNMENT_SOURCE_KEYS,
} from "@/routes/_layout/_authed/assignments/-assignment-form";

/** 下拉查不到匹配项时的兜底：截一段 id 前缀，比整串 GUID 更适合塞进表格单元格。 */
export function shortId(id: string | undefined): string {
  return id ? id.slice(0, 8) : "";
}

/** 考勤组名称单元格：id → 名称查表。分配页与规则页（Task 4）共用，故放共享位置而非页面内联。 */
export function GroupCell(props: { id: string | undefined }) {
  const label = useAttendanceGroupLabels().get(props.id ?? "");
  return <span>{label ?? shortId(props.id)}</span>;
}

/** 部门名称单元格，复用理由同 GroupCell。 */
export function DepartmentCell(props: { id: string | undefined }) {
  const options = useDepartmentOptions();
  const label = options.find((option) => option.value === props.id)?.label;
  return <span>{label ?? shortId(props.id)}</span>;
}

/** 员工名称单元格：姓名由列表端点按页带出；只有员工行缺失时才没有姓名，这时截 id 前缀而不留空白格。 */
export function EmployeeCell(props: { name: string | null | undefined; id: string | undefined }) {
  return <span>{props.name || shortId(props.id)}</span>;
}

const ASSIGNMENT_SOURCE_STATUS: Record<number, Status> = {
  [ASSIGNMENT_SOURCE.Manual]: "neutral",
  [ASSIGNMENT_SOURCE.DepartmentRule]: "info",
  [ASSIGNMENT_SOURCE.DefaultGroup]: "neutral",
  [ASSIGNMENT_SOURCE.TagRule]: "info",
  [ASSIGNMENT_SOURCE.Roster]: "info",
};

/** 分配来源徽章：分配页的列与「分配与规则」抽屉共用。 */
export function AssignmentSourceBadge(props: { source: number | undefined }) {
  const L = useLocalization();
  const value = props.source ?? ASSIGNMENT_SOURCE.Manual;
  const key = ASSIGNMENT_SOURCE_KEYS[value];
  return (
    <StatusBadge status={ASSIGNMENT_SOURCE_STATUS[value] ?? "neutral"}>
      {key ? L(key) : value}
    </StatusBadge>
  );
}
