import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useMemo } from "react";
import { useGetApiAttendanceAttendanceGroups } from "@/api/endpoints/attendance-group/attendance-group";
import { useGetApiAttendanceDepartments } from "@/api/endpoints/department/department";
import { useGetApiAttendanceEmployeeTags } from "@/api/endpoints/employee-tag/employee-tag";
import {
  getApiAttendanceEmployees,
  useGetApiAttendanceEmployees,
  useGetApiAttendanceEmployeesId,
} from "@/api/endpoints/employee/employee";
import { useGetApiAttendanceHolidayCalendars } from "@/api/endpoints/holiday-calendar/holiday-calendar";
import { useGetApiAttendanceShifts } from "@/api/endpoints/shift/shift";
import { getApiIdentityUsers } from "@/api/endpoints/user/user";
import {
  type DepartmentNodeData,
  flattenWithDepth,
} from "@/components/attendance/department-tree";
import type {
  JcStackAttendanceDirectoryEmployeeDto,
  JcStackAttendancePolicyHolidayCalendarDto,
} from "@/api/models";

export interface LookupOption {
  value: string;
  label: string;
  /** 空间受限处（如预览格）用的短名；缺省时调用方回落到 label。 */
  short?: string;
}

/** 配置类实体数量有限，一次取完比分页省事。员工不在此列：人数会超过单次查询上限，
 *  下拉走远程搜索 loadEmployeeOptions，列表行的姓名由各列表端点带出。 */
const ALL = { MaxResultCount: 1000 };

/** id 恒为选项值；显示名缺失时回落到 id，避免下拉里出现看不见的空条目。 */
export function toOptions<T extends { id?: string }>(
  items: T[] | null | undefined,
  label: (item: T) => string | null | undefined,
  short?: (item: T) => string | null | undefined,
): LookupOption[] {
  return (items ?? []).map((item) => ({
    value: item.id ?? "",
    label: label(item) || (item.id ?? ""),
    short: short?.(item) || undefined,
  }));
}

export function useShiftOptions(): LookupOption[] {
  const { data } = useGetApiAttendanceShifts(ALL);
  return toOptions(
    data?.items,
    (shift) => (shift.code ? `${shift.code} · ${shift.name}` : shift.name),
    (shift) => shift.name || shift.code,
  );
}

function attendanceGroupLabel(group: { code?: string | null; name?: string | null }) {
  return group.code ? `${group.code} · ${group.name}` : group.name;
}

/**
 * 考勤组下拉只列启用中的组。`keepId` 是表单当前已选的组：它若已停用仍保留在末尾并标注，
 * 否则编辑一条历史记录时下拉会显示空白。
 */
export function useAttendanceGroupOptions(keepId?: string | null): LookupOption[] {
  const L = useLocalization();
  const { data } = useGetApiAttendanceAttendanceGroups(ALL);
  return useMemo(() => {
    const items = data?.items ?? [];
    const options = toOptions(
      items.filter((group) => group.isActive),
      attendanceGroupLabel,
    );
    const kept = keepId ? items.find((group) => group.id === keepId && !group.isActive) : undefined;
    if (kept) {
      options.push({
        value: kept.id as string,
        label: L("App::AttendanceGroupInactive", attendanceGroupLabel(kept) || (kept.id as string)),
      });
    }
    return options;
  }, [data, keepId, L]);
}

/** 考勤组 id → 显示名，含已停用的组；用于展示已有记录，不用于下拉。 */
export function useAttendanceGroupLabels(): Map<string, string> {
  const { data } = useGetApiAttendanceAttendanceGroups(ALL);
  return useMemo(
    () => new Map(toOptions(data?.items, attendanceGroupLabel).map((option) => [option.value, option.label])),
    [data],
  );
}

/**
 * 考勤组 id → 排班模式类型（0 周排、1 大小周、2 循环）查表，分配表单据此决定「覆盖基准日」
 * 字段是否显示。与 useAttendanceGroupOptions 共用同一条 `ALL` 查询，命中同一份 react-query
 * 缓存，不会为此额外发一次请求。
 */
export function useAttendanceGroupWorkPatternTypes(): Map<string, number> {
  const { data } = useGetApiAttendanceAttendanceGroups(ALL);
  return useMemo(() => {
    const map = new Map<string, number>();
    for (const group of data?.items ?? []) {
      if (group.id !== undefined && group.workPattern?.type !== undefined) {
        map.set(group.id, group.workPattern.type);
      }
    }
    return map;
  }, [data]);
}

/**
 * 考勤组按 code 绑定节假日日历，同一 code 每年各一条记录；下拉按 code 去重，
 * 取年份最新的一条作展示（编码相同则规则口径以最新年份为准）。
 */
export function useHolidayCalendarOptions(): LookupOption[] {
  const L = useLocalization();
  const { data } = useGetApiAttendanceHolidayCalendars(ALL);
  const latestByCode = new Map<string, JcStackAttendancePolicyHolidayCalendarDto>();
  for (const item of data?.items ?? []) {
    if (!item.isActive || !item.code) continue;
    const current = latestByCode.get(item.code);
    if (!current || (item.year ?? 0) > (current.year ?? 0)) latestByCode.set(item.code, item);
  }
  return [...latestByCode.values()].map((item) => ({
    value: item.code as string,
    label: item.isDefault
      ? `${item.code} · ${item.name} (${L("App::HolidayCalendar:IsDefault")})`
      : `${item.code} · ${item.name}`,
  }));
}

/** 只列在用标签：停用的标签不覆盖任何人，让它出现在「建规则」的下拉里只会建出一条空规则。 */
export function useEmployeeTagOptions(): LookupOption[] {
  const { data } = useGetApiAttendanceEmployeeTags({ ActiveOnly: true, ...ALL });
  return toOptions(data?.items, (tag) => tag.name);
}

export function useDepartmentOptions(): LookupOption[] {
  const { data } = useGetApiAttendanceDepartments();
  return toOptions(data?.items, (department) => department.name);
}

/**
 * 部门原始层级数据（扁平带 parentId），供要自己建树的组件用；与 useDepartmentOptions
 * 共用同一条查询缓存。
 */
export function useDepartmentNodes(): DepartmentNodeData[] {
  const { data } = useGetApiAttendanceDepartments();
  return useMemo(
    () =>
      (data?.items ?? [])
        .filter((department) => department.id !== undefined)
        .map((department) => ({
          id: department.id as string,
          name: department.name || (department.id as string),
          parentId: department.parentId ?? undefined,
        })),
    [data],
  );
}

export interface DepartmentTreeOption extends LookupOption {
  depth: number;
}

/**
 * 部门按层级展开成带深度的扁平选项，供要缩进显示的多选列表用。部门端点返回的是带
 * `parentId` 的扁平表，层级要自己还原；与 useDepartmentOptions 共用同一条查询缓存。
 */
export function useDepartmentTreeOptions(): DepartmentTreeOption[] {
  const nodes = useDepartmentNodes();
  return useMemo(
    () =>
      flattenWithDepth(nodes).map(({ item, depth }) => ({
        value: item.id,
        label: item.name,
        depth,
      })),
    [nodes],
  );
}

/**
 * 员工可能上千人，用远程搜索而不是一次取完。
 * 交给 ComboboxField 的 loadOptions，组件内部已带 400ms 防抖。
 */
export async function loadEmployeeOptions(keyword: string): Promise<LookupOption[]> {
  const data = await getApiAttendanceEmployees({ Filter: keyword, MaxResultCount: 50 });
  return toOptions(data.items, (employee) =>
    employee.employeeNo ? `${employee.employeeNo} · ${employee.name}` : employee.name,
  );
}

/** 账号体系的用户远程搜索，供管理员按用户筛选；需 AbpIdentity.Users（lookup 端点只授权给 OAuth 客户端）。 */
export async function loadUserOptions(keyword: string): Promise<LookupOption[]> {
  const data = await getApiIdentityUsers({ Filter: keyword, MaxResultCount: 50 });
  return toOptions(data.items, (user) =>
    user.name ? `${user.name}（${user.userName}）` : user.userName,
  );
}

export function employeeLabel(employee: JcStackAttendanceDirectoryEmployeeDto): string {
  const label = employee.employeeNo ? `${employee.employeeNo} · ${employee.name}` : employee.name;
  return label || (employee.id ?? "");
}

/**
 * 员工筛选框已选值的回显条目：远程搜索的下拉拿不到预置值的标签（切页签、深链带进来的 EmployeeId），
 * 按 id 只取这一个人，不取全量员工——员工数超过单次查询上限，全量查表必有人查不到。
 */
export function useEmployeeOptionSeed(employeeId: string | undefined): LookupOption[] | undefined {
  const { data } = useGetApiAttendanceEmployeesId(employeeId ?? "", {
    query: { enabled: Boolean(employeeId), retry: false },
  });
  return useMemo(
    () =>
      employeeId
        ? [{ value: employeeId, label: data?.id === employeeId ? employeeLabel(data) : employeeId }]
        : undefined,
    [employeeId, data],
  );
}

/**
 * 只勾了 `Attendance.Punches`/`Attendance.Requests` 而未勾 `Attendance.Employees` 的角色，
 * 员工查询会 403（`EmployeeAppService` 整类挂着 `Employees.Default`），但打卡记录、假勤申请
 * 两页的员工筛选走的是 `loadEmployeeOptions`（远程 combobox loader），失败态不会冒泡成可见的
 * UI 错误。这里单独发一次探测请求（`retry: false` 避免连续 403 白白重试），供两页渲染降级提示。
 */
export function useEmployeeLookupUnavailable(): boolean {
  const { isError } = useGetApiAttendanceEmployees(
    { MaxResultCount: 1 },
    { query: { retry: false } },
  );
  return isError;
}
