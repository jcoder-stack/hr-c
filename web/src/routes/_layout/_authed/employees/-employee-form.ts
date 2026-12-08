import { z } from "zod";
import type {
  JcStackAttendanceDirectoryEmployeeDepartmentDto,
  JcStackAttendanceDirectoryImportBatchRefDto,
  JcStackAttendanceDirectoryEmployeeDto,
  JcStackAttendanceDirectoryEmployeeExternalIdDto,
  JcStackAttendanceDirectoryUpdateEmployeeDto,
} from "@/api/models";
import { JcStackAttendanceDirectoryExternalIdProvider } from "@/api/models";
import {
  putApiAttendanceEmployeesIdBody,
  putApiAttendanceEmployeesIdBodyEmployeeNoMax,
} from "@/api/schemas/employee/employee";
import { IMPORT_KIND_KEYS } from "@/routes/_layout/_authed/imports/-imports";

/** 姓名、部门、职务、入离职与状态以企微花名册为准，界面只留工号可改。 */
export interface EmployeeFormValues {
  employeeNo: string;
}

export const EMPLOYEE_STATUS_KEYS: Record<number, string> = {
  0: "App::EmployeeStatus:Active",
  1: "App::EmployeeStatus:Left",
};

/** 对应后端 JcStack.Attendance.Directory.PayType；取最近一次写入：HR 花名册导入或员工页人工调整。 */
export const PAY_TYPE_KEYS: Record<number, string> = {
  0: "App::PayType:Monthly",
  1: "App::PayType:GeneralHourly",
  2: "App::PayType:Hourly",
  3: "App::PayType:Piece",
};

/** 计薪方式选择框的取值：null（未标记）与 0–3 共用一个字符串空间。 */
export const PAY_TYPE_UNMARKED = "unmarked";

export function payTypeToSelectValue(payType: number | null | undefined): string {
  return payType == null ? PAY_TYPE_UNMARKED : String(payType);
}

export function selectValueToPayType(value: string): number | null {
  return value === PAY_TYPE_UNMARKED ? null : Number(value);
}

export const EMPTY_VALUES: EmployeeFormValues = { employeeNo: "" };

export function toValues(record: JcStackAttendanceDirectoryEmployeeDto): EmployeeFormValues {
  return { employeeNo: record.employeeNo ?? "" };
}

/** 企微账号是导入的连接键，界面不编辑；PUT 要整体替换 externalIds，必须把读到的原样带回。 */
export function toInput(
  values: EmployeeFormValues,
  record: JcStackAttendanceDirectoryEmployeeDto,
): JcStackAttendanceDirectoryUpdateEmployeeDto {
  return {
    employeeNo: values.employeeNo || undefined,
    externalIds: record.externalIds,
  };
}

/**
 * 以 PUT body schema 为基底：externalIds 不在表单里，去掉；employeeNo 在生成 schema 里可空，
 * 表单值恒为字符串、未填时是空串，收紧成纯字符串。
 */
export function createEmployeeSchema() {
  return putApiAttendanceEmployeesIdBody.omit({ externalIds: true }).extend({
    employeeNo: z.string().max(putApiAttendanceEmployeesIdBodyEmployeeNoMax),
  });
}

/** 有解绑权限、且这名员工确实挂着企微账号，才在行菜单露出「解绑企微账号」。 */
export function canUnbindWecomAccount(
  canBind: boolean,
  externalIds: readonly Pick<JcStackAttendanceDirectoryEmployeeExternalIdDto, "provider">[] | null | undefined,
): boolean {
  if (!canBind) return false;
  return (externalIds ?? []).some(
    (item) => item.provider === JcStackAttendanceDirectoryExternalIdProvider.NUMBER_0,
  );
}

/** 单条部门路径：只有一家公司，去掉公司那一级。花名册同步前建的旧部门直接挂在根上、首段不是公司，原样显示。 */
function formatDepartmentPath(path: readonly string[] | null | undefined): string {
  const segments = path ?? [];
  const belowCompany = segments.length > 1 && segments[0].endsWith("公司") ? segments.slice(1) : segments;
  return belowCompany.join("/");
}

export interface DepartmentsDisplay {
  /** 列表单元格：第一个部门路径，多于一个再追加「等 n 个」。 */
  text: string;
  /** hover 提示：全部部门路径按行拼接。 */
  title: string;
}

/**
 * 员工可能同时属于多个部门（企微花名册顺序，已在 Order 上排好）。列表列只显示第一条，
 * 用 moreText 补「等 n 个」（i18n 词条 App::EmployeeDepartmentsMore），title 留全量供 hover 查看。
 * 没有部门数据（旧快照或空列表）时退回 departmentName 字符串，再退回「—」。
 */
export function departmentPathText(
  departments: readonly Pick<JcStackAttendanceDirectoryEmployeeDepartmentDto, "path">[] | null | undefined,
  fallback: string | null | undefined,
  moreText: (count: number) => string,
): DepartmentsDisplay {
  const list = departments ?? [];
  if (list.length === 0) {
    const text = fallback || "—";
    return { text, title: text };
  }
  const paths = list.map((item) => formatDepartmentPath(item.path) || "—");
  const text = paths.length > 1 ? `${paths[0]}${moreText(paths.length - 1)}` : paths[0];
  return { text, title: paths.join("\n") };
}

/**
 * 列表列只放最末一级部门（HR 认的是「产品A生产部」，整条路径会把列压窄到两头都看不全），
 * 多部门照旧追加「等 n 个」；title 仍是全部完整路径，悬停可查。
 */
export function departmentLeafText(
  departments: readonly Pick<JcStackAttendanceDirectoryEmployeeDepartmentDto, "path">[] | null | undefined,
  fallback: string | null | undefined,
  moreText: (count: number) => string,
): DepartmentsDisplay {
  const full = departmentPathText(departments, fallback, moreText);
  const list = departments ?? [];
  if (list.length === 0) return full;
  const leaf = list[0].path?.at(-1) || "—";
  return { text: list.length > 1 ? `${leaf}${moreText(list.length - 1)}` : leaf, title: full.title };
}

export interface UnbindResultBatchLink {
  batchId: string;
  /** 已知种类给 i18n 词条键，未知种类（前端未同步的新 ImportKind）给数值原文。 */
  kindKey: string | undefined;
  kindText: string;
  fileName: string;
}

/** 解绑结果态的批次链接：丢掉没有 Id 的项（无法跳转），按后端顺序截到 max 条。 */
export function unbindResultBatchLinks(
  batches: readonly JcStackAttendanceDirectoryImportBatchRefDto[] | null | undefined,
  max: number,
): { links: UnbindResultBatchLink[]; hiddenCount: number } {
  const linkable = (batches ?? []).filter(
    (batch): batch is typeof batch & { batchId: string } => Boolean(batch.batchId),
  );
  const links = linkable.slice(0, max).map((batch) => ({
    batchId: batch.batchId,
    kindKey: batch.kind === undefined ? undefined : IMPORT_KIND_KEYS[batch.kind],
    kindText: String(batch.kind ?? ""),
    fileName: batch.fileName ?? "",
  }));
  return { links, hiddenCount: linkable.length - links.length };
}
