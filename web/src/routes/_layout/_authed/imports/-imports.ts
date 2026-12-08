import { toIsoDate } from "@/components/attendance/time";
import type {
  JcStackAttendanceImportImportBatchDto,
  JcStackAttendanceImportImportBatchSkipDto,
} from "@/api/models";
import {
  JcStackAttendanceImportImportBatchOrigin,
  JcStackAttendanceImportImportKind,
} from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";

/** 照 src/api/models/jcStackAttendanceImportImportKind.ts 的实际成员抄，
 *  对应后端 JcStack.Attendance.Import.ImportKind：Punch=0…Makeup=4、Roster=5、Schedule=6、Termination=7、Tag=8、HrRoster=9、Overtime=10、FrontlineSheet=11、OvertimeMachine=12。 */
export const IMPORT_KIND = {
  Punch: 0,
  Leave: 1,
  Outing: 2,
  BusinessTrip: 3,
  Makeup: 4,
  Roster: 5,
  Schedule: 6,
  Termination: 7,
  Tag: 8,
  HrRoster: 9,
  Overtime: 10,
  FrontlineSheet: 11,
  OvertimeMachine: 12,
} as const;

export const IMPORT_KIND_KEYS: Record<number, string> = {
  [IMPORT_KIND.Punch]: "App::ImportKind:Punch",
  [IMPORT_KIND.Leave]: "App::ImportKind:Leave",
  [IMPORT_KIND.Outing]: "App::ImportKind:Outing",
  [IMPORT_KIND.BusinessTrip]: "App::ImportKind:BusinessTrip",
  [IMPORT_KIND.Makeup]: "App::ImportKind:Makeup",
  [IMPORT_KIND.Roster]: "App::ImportKind:Roster",
  [IMPORT_KIND.Schedule]: "App::ImportKind:Schedule",
  [IMPORT_KIND.Termination]: "App::ImportKind:Termination",
  [IMPORT_KIND.Tag]: "App::ImportKind:Tag",
  [IMPORT_KIND.HrRoster]: "App::ImportKind:HrRoster",
  [IMPORT_KIND.Overtime]: "App::ImportKind:Overtime",
  [IMPORT_KIND.FrontlineSheet]: "App::ImportKind:FrontlineSheet",
  [IMPORT_KIND.OvertimeMachine]: "App::ImportKind:OvertimeMachine",
};

/** 上传入口可选的种类。企微花名册、离职记录、企微标签已由 HR 花名册取代，只隐藏入口；
 *  历史批次照旧在列表与详情里按原种类显示，所以 IMPORT_KIND_KEYS 保留它们。 */
export const UPLOAD_KINDS: readonly number[] = [
  IMPORT_KIND.HrRoster,
  IMPORT_KIND.Punch,
  IMPORT_KIND.Leave,
  IMPORT_KIND.Outing,
  IMPORT_KIND.BusinessTrip,
  IMPORT_KIND.Makeup,
  IMPORT_KIND.Overtime,
  IMPORT_KIND.Schedule,
  IMPORT_KIND.FrontlineSheet,
  IMPORT_KIND.OvertimeMachine,
];

/** 加班机导出的是旧版 `.xls`，后端只对这一种放开；其余种类仍只收 `.xlsx`。 */
export function acceptedFiles(kind: string | number | undefined): string {
  return String(kind ?? "") === String(IMPORT_KIND.OvertimeMachine) ? ".xls,.xlsx" : ".xlsx";
}

/** HR 花名册按月提供、一线文员表按月取表比对，后端要求带所属月份。 */
export function needsMonth(kind: string | number | undefined): boolean {
  const k = String(kind ?? "");
  return k === String(IMPORT_KIND.HrRoster) || k === String(IMPORT_KIND.FrontlineSheet);
}

/** 一线文员表一次可选多份，每份各成一个批次；其余种类一次一份。 */
export function allowsMultipleFiles(kind: string | number | undefined): boolean {
  return String(kind ?? "") === String(IMPORT_KIND.FrontlineSheet);
}

/** 所属月份候选：从 today（yyyy-MM-dd）所在月往前 count 个月。值给后端 DateOnly（月首日），标签只显示年月。 */
export function monthOptions(today: string, count: number): { value: string; label: string }[] {
  const year = Number(today.slice(0, 4));
  const month0 = Number(today.slice(5, 7)) - 1;
  const options: { value: string; label: string }[] = [];
  for (let i = 0; i < count; i++) {
    const label = toIsoDate(Date.UTC(year, month0 - i, 1)).slice(0, 7);
    options.push({ value: `${label}-01`, label });
  }
  return options;
}

export function validateImportMonth(kind: string, month: string): boolean {
  return !needsMonth(kind) || month.length > 0;
}

/** 目录类导入（花名册（企微与 HR）、离职记录、企微标签）就地更新，没有可删的记录，后端拒绝回滚。 */
const DIRECTORY_KINDS = [
  IMPORT_KIND.Roster,
  IMPORT_KIND.Termination,
  IMPORT_KIND.Tag,
  IMPORT_KIND.HrRoster,
].map(String);

export function isInPlaceUpdate(kind: string | number | undefined): boolean {
  return DIRECTORY_KINDS.includes(String(kind ?? ""));
}

/** 照后端 ImportKindExtensions.HasDateCoverage：花名册（企微）、离职记录、企微标签没有数据区间，
 *  HR 花名册按月导入、有区间，与另外两类目录导入并不一样。 */
const NO_DATE_COVERAGE_KINDS = [IMPORT_KIND.Roster, IMPORT_KIND.Termination, IMPORT_KIND.Tag].map(
  String,
);

export function hasDateCoverage(kind: string | number | undefined): boolean {
  return !NO_DATE_COVERAGE_KINDS.includes(String(kind ?? ""));
}

const IMPORT_KIND_VALUES = Object.values(JcStackAttendanceImportImportKind);

/** 筛选与表单里的种类都是三态字符串，端点参数却是生成的枚举联合类型；
 *  经取值表回查而不是 `Number(...)` 硬转，非法输入自然落成 undefined。 */
export function toImportKind(value: unknown): JcStackAttendanceImportImportKind | undefined {
  return IMPORT_KIND_VALUES.find((kind) => String(kind) === String(value ?? ""));
}

/** 照 src/api/models/jcStackAttendanceImportImportBatchOrigin.ts：上传=0、接口同步=1。 */
export const IMPORT_ORIGIN = { Upload: 0, Sync: 1 } as const;

export const IMPORT_ORIGIN_KEYS: Record<number, string> = {
  [IMPORT_ORIGIN.Upload]: "App::ImportOrigin:Upload",
  [IMPORT_ORIGIN.Sync]: "App::ImportOrigin:Sync",
};

const IMPORT_ORIGIN_VALUES = Object.values(JcStackAttendanceImportImportBatchOrigin);

/** 来源筛选只有「上传」「接口同步」两项，没有「全部」：后端不带参数时按「上传」查，
 *  所以两项都显式发值，不依赖后端缺省；其余输入落成 undefined。 */
export function toImportOrigin(value: unknown): JcStackAttendanceImportImportBatchOrigin | undefined {
  return IMPORT_ORIGIN_VALUES.find((origin) => String(origin) === String(value ?? ""));
}

/** 生成的枚举成员名是 NUMBER_0/1/2，读不出语义；按后端 ImportBatchStatus 的取值另立一份。 */
export const IMPORT_BATCH_STATUS = {
  Imported: 0,
  Failed: 1,
  RolledBack: 2,
} as const;

export const IMPORT_STATUS_KEYS: Record<number, string> = {
  0: "App::ImportStatus:Imported",
  1: "App::ImportStatus:Failed",
  2: "App::ImportStatus:RolledBack",
};

export const IMPORT_STATUS_TONE: Record<number, Status> = {
  0: "success",
  1: "error",
  2: "neutral",
};

/** 照 src/api/models/jcStackAttendanceImportImportRowOutcome.ts：Failed=0、Revoked=1、Warning=2、Skipped=3。
 *  rows 只记异常行，成功行不落库，所以这里没有「成功」一档。 */
export const ROW_OUTCOME_KEYS: Record<number, string> = {
  0: "App::ImportRowOutcome:Failed",
  1: "App::ImportRowOutcome:Revoked",
  2: "App::ImportRowOutcome:Warning",
  3: "App::ImportRowOutcome:Skipped",
};

export const ROW_OUTCOME_TONE: Record<number, Status> = {
  0: "error",
  1: "info",
  2: "warning",
  3: "neutral",
};

/** 只有真正写过库的批次才谈得上回滚（接口同步的批次后端一律拒绝回滚）：试运行没写任何记录，失败与已回滚的批次也没有可撤的内容。 */
export function canRollback(
  batch: Pick<JcStackAttendanceImportImportBatchDto, "status" | "dryRun" | "kind" | "origin">,
): boolean {
  if (isInPlaceUpdate(batch.kind)) return false;
  if (batch.origin === IMPORT_ORIGIN.Sync) return false;
  return batch.status === IMPORT_BATCH_STATUS.Imported && batch.dryRun !== true;
}

/** 照后端 JcStack.Attendance.Import.ImportSkipReason。生成的枚举成员名是 NUMBER_0/1/2，读不出语义。 */
export const SKIP_REASON_KEYS: Record<number, string> = {
  0: "App::ImportSkipReason:Unspecified",
  1: "App::ImportSkipReason:LeaveNoPunchRequired",
  2: "App::ImportSkipReason:MissingPunch",
  3: "App::ImportSkipReason:DuplicateMinute",
  4: "App::ImportSkipReason:MakeupAlreadyPresent",
  5: "App::ImportSkipReason:PeriodClosed",
  6: "App::ImportSkipReason:StaleExport",
  7: "App::ImportSkipReason:NoChange",
  8: "App::ImportSkipReason:AccountNotInRoster",
  9: "App::ImportSkipReason:UnsupportedTagMemberType",
  10: "App::ImportSkipReason:DuplicateInFile",
  11: "App::ImportSkipReason:ManualTagNotAdopted",
  12: "App::ImportSkipReason:AccountNotBound",
  13: "App::ImportSkipReason:AccountIgnored",
  14: "App::ImportSkipReason:BeforeRosterStart",
};

const ACCOUNT_NOT_BOUND_REASON = 12;

/** 账号未绑定员工被跳过的行数；批次没有这类跳过时返回 0，用于决定是否显示去绑定的引导。 */
export function notBoundSkipCount(
  skips: JcStackAttendanceImportImportBatchSkipDto[] | null | undefined,
): number {
  return (skips ?? [])
    .filter((skip) => skip.reason === ACCOUNT_NOT_BOUND_REASON)
    .reduce((sum, skip) => sum + (skip.count ?? 0), 0);
}

/** 试运行没有真的写库，回滚/失败的批次也不代表当下的绑定状态，
 *  这类批次下的未绑定跳过不该引导 HR 去处理。 */
export function showNotBoundHint(
  batch: Pick<JcStackAttendanceImportImportBatchDto, "status" | "dryRun" | "skips">,
): boolean {
  if (batch.status !== IMPORT_BATCH_STATUS.Imported || batch.dryRun === true) return false;
  return notBoundSkipCount(batch.skips) > 0;
}
