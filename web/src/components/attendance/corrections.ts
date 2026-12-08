import type {
  JcStackAttendanceCorrectionCorrectionDto as CorrectionDto,
  JcStackAttendanceCorrectionCreateCorrectionDto as CreateCorrectionDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
  PostApiAttendanceCorrectionsBody as CreateCorrectionBody,
} from "@/api/models";
import type { Status } from "@/components/abp/table/status-badge";
import { isPresumedPresent } from "@/components/attendance/settlement-mode";

/** 照 src/api/models/jcStackAttendanceCorrectionCorrectionKind.ts 的实际成员抄，
 *  对应后端 JcStack.Attendance.Correction.CorrectionKind。 */
export const CORRECTION_KIND = {
  AddPunch: 0,
  VoidPunch: 1,
  AddRequest: 2,
  ExcuseDay: 3,
  Confirm: 4,
  ConfirmSchedule: 5,
  LeaveDuration: 6,
  ClerkDay: 7,
  KeepSystem: 8,
} as const;

export const CORRECTION_KIND_KEYS: Record<number, string> = {
  0: "App::CorrectionKind:AddPunch",
  1: "App::CorrectionKind:VoidPunch",
  2: "App::CorrectionKind:AddRequest",
  3: "App::CorrectionKind:ExcuseDay",
  4: "App::CorrectionKind:Confirm",
  5: "App::CorrectionKind:ConfirmSchedule",
  6: "App::CorrectionKind:LeaveDuration",
  7: "App::CorrectionKind:ClerkDay",
  8: "App::CorrectionKind:KeepSystem",
};

export const CORRECTION_STATUS = { Active: 0, Revoked: 1 } as const;

export const CORRECTION_STATUS_KEYS: Record<number, string> = {
  0: "App::CorrectionStatus:Active",
  1: "App::CorrectionStatus:Revoked",
};

/** 生效中的纠正用 success，作废的只剩记录价值，退到 neutral。 */
export const CORRECTION_STATUS_TONE: Record<number, Status> = { 0: "success", 1: "neutral" };

/** 与后端 AttendanceConsts 对齐的上传约束（技术上限，不是业务口径）：前端先挡一道，
 *  免得 10 MB 的文件传到一半才被拒。 */
export const MAX_CORRECTION_ATTACHMENTS = 5;
export const MAX_CORRECTION_ATTACHMENT_BYTES = 10 * 1024 * 1024;
export const CORRECTION_ATTACHMENT_CONTENT_TYPES = [
  "image/jpeg",
  "image/png",
  "application/pdf",
  "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
  "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
];

export const CORRECTION_ATTACHMENT_ACCEPT = ".jpg,.jpeg,.png,.pdf,.docx,.xlsx";

/** 理由的最短字数与后端 MinCorrectionReasonLength 一致。 */
export const MIN_CORRECTION_REASON_LENGTH = 5;

export interface AttachmentIssue {
  /** i18n 词条键。 */
  key: string;
  /** 命中的文件名；数量超限没有具体文件，留空。 */
  fileName?: string;
}

interface FileLike {
  name: string;
  size: number;
  type: string;
}

/** 数量、单个大小、内容类型三条各自独立报错：一次把所有不合格的文件列全，
 *  HR 才不用一个一个试。 */
export function validateAttachments(files: readonly FileLike[]): AttachmentIssue[] {
  const issues: AttachmentIssue[] = [];
  if (files.length > MAX_CORRECTION_ATTACHMENTS) {
    issues.push({ key: "App::CorrectionAttachmentTooMany" });
  }
  for (const file of files) {
    if (file.size > MAX_CORRECTION_ATTACHMENT_BYTES) {
      issues.push({ key: "App::CorrectionAttachmentTooLarge", fileName: file.name });
    }
    if (!CORRECTION_ATTACHMENT_CONTENT_TYPES.includes(file.type)) {
      issues.push({ key: "App::CorrectionAttachmentBadType", fileName: file.name });
    }
  }
  return issues;
}

export interface CorrectionFormValues {
  kind: string;
  /** 补打卡的时刻，"HH:mm"。 */
  punchTime: string;
  punchKind: string;
  /** 这次补卡是否计入补卡次数；设备故障等公司原因的补卡由 HR 取消勾选。 */
  countAsMakeup: boolean;
  /** 补的是上班卡还是下班卡（PunchType 的字符串值）；空串即没选，这张卡不参与按打卡匹配班次。 */
  punchSide: string;
  /** 作废打卡选中的卡 id。 */
  punchId: string;
  requestKind: string;
  leaveType: string;
  granularity: string;
  startPart: string;
  endPart: string;
  /** 按小时粒度的假勤单起止时刻，"HH:mm"。 */
  startTime: string;
  endTime: string;
  /** 申报时长与单位：预览按考勤组口径预填，HR 可改成线下批的口径。 */
  statedDuration: string;
  statedUnit: string;
  /** 补假勤单与豁免判定可跨日；其余形式跟随当天。 */
  dateFrom: string;
  dateTo: string;
  /** 判定日结果豁免掉的标志位掩码。 */
  excusedFlags: number;
  reason: string;
}

/** 起止时刻默认取这天班次的首段开始与末段结束：整天假是最常见的一张单，不该让 HR 自己敲。 */
export function emptyCorrectionForm(
  date: string,
  shift?: { start?: string; end?: string },
): CorrectionFormValues {
  return {
    kind: String(CORRECTION_KIND.AddPunch),
    punchTime: "",
    punchKind: "0",
    countAsMakeup: true,
    punchSide: "",
    punchId: "",
    requestKind: String(REQUEST_KIND.Leave),
    leaveType: "",
    granularity: String(GRANULARITY.Hourly),
    startPart: "0",
    endPart: "1",
    startTime: shift?.start ?? "",
    endTime: shift?.end ?? "",
    statedDuration: "",
    statedUnit: String(DURATION_UNIT.Hours),
    dateFrom: date,
    dateTo: date,
    excusedFlags: 0,
    reason: "",
  };
}

/** 照 src/api/models/jcStackAttendanceRequestRequestKind.ts 抄。 */
export const REQUEST_KIND = { Leave: 0, Outing: 1, BusinessTrip: 2 } as const;

export const GRANULARITY = { Hourly: 0, HalfDay: 1 } as const;

export const DURATION_UNIT = { Hours: 0, Days: 1 } as const;

/**
 * 这张单按半天还是按时刻，由申请类型决定，不由 HR 选：
 * 外出实体要求起止时刻，出差实体只存上下午，只有请假两种都收。
 */
export function isHalfDayRequest(values: CorrectionFormValues): boolean {
  const kind = Number(values.requestKind);
  if (kind === REQUEST_KIND.BusinessTrip) return true;
  if (kind === REQUEST_KIND.Outing) return false;
  return Number(values.granularity) === GRANULARITY.HalfDay;
}

/** 请假才有「按半天」这个开关；另外两种的形态是模型定死的。 */
export function canChooseGranularity(values: CorrectionFormValues): boolean {
  return Number(values.requestKind) === REQUEST_KIND.Leave;
}

const REQUEST_KIND_LEAVE = REQUEST_KIND.Leave;

/** 生成的枚举是字面量联合（`0 | 1 | 2`），表单里只有字符串；这里统一收口做一次断言，
 *  免得每个字段各写一遍 `as`。取值本身来自各字段的选项表，不会越界。 */
const num = <T extends number>(value: string): T | undefined => {
  if (value === "") return undefined;
  const parsed = Number(value);
  return Number.isNaN(parsed) ? undefined : (parsed as T);
};

/** 后端的 `*Local` 字段是不带时区的本地墙钟时间，拼字符串而不是用 `Date`：
 *  经 `Date` 会按浏览器时区再换算一次，把 08:30 发成别的钟点。 */
const localDateTime = (date: string, time: string): string => `${date}T${time}:00`;

/**
 * 表单值 → 新建纠正 DTO。按形式只带对应的那几个字段：多带的字段后端会照收，
 * 落进纠正记录就成了一条没人授权的说明。
 */
export function toCreateCorrectionDto(
  employeeId: string,
  date: string,
  values: CorrectionFormValues,
): CreateCorrectionDto {
  const kind = Number(values.kind) as CreateCorrectionDto["kind"];
  const base = { employeeId, kind, dateFrom: date, dateTo: date, reason: values.reason.trim() };
  switch (kind) {
    case CORRECTION_KIND.AddPunch:
      return {
        ...base,
        punchAtLocal: localDateTime(date, values.punchTime),
        punchKind: num(values.punchKind),
        countAsMakeup: values.countAsMakeup,
        punchSide: num(values.punchSide),
      };
    case CORRECTION_KIND.VoidPunch:
      return { ...base, punchId: values.punchId };
    case CORRECTION_KIND.AddRequest: {
      const requestKind = num<NonNullable<CreateCorrectionDto["requestKind"]>>(values.requestKind);
      const halfDay = isHalfDayRequest(values);
      const dateFrom = values.dateFrom || date;
      const dateTo = values.dateTo || dateFrom;
      return {
        ...base,
        dateFrom,
        dateTo,
        requestKind,
        leaveType: requestKind === REQUEST_KIND_LEAVE ? num(values.leaveType) : undefined,
        granularity: (halfDay ? GRANULARITY.HalfDay : GRANULARITY.Hourly) as NonNullable<
          CreateCorrectionDto["granularity"]
        >,
        startPart: halfDay ? num(values.startPart) : undefined,
        endPart: halfDay ? num(values.endPart) : undefined,
        startLocal: halfDay || !values.startTime ? undefined : localDateTime(dateFrom, values.startTime),
        endLocal: halfDay || !values.endTime ? undefined : localDateTime(dateTo, values.endTime),
        // 留空时后端按这个人考勤组的假勤口径算出来，与抽屉里预填的是同一个值
        statedDuration: num(values.statedDuration),
        statedUnit: num(values.statedUnit),
      };
    }
    default: {
      // 豁免按区间逐日铺开：整月零打卡的人逐天建三十条纠正没有意义
      const dateFrom = values.dateFrom || date;
      const dateTo = values.dateTo || dateFrom;
      return {
        ...base,
        dateFrom,
        dateTo,
        excusedFlags: values.excusedFlags as CreateCorrectionDto["excusedFlags"],
      };
    }
  }
}

/** multipart 的字段名是 PascalCase（后端按 `CreateCorrectionInput` 的属性名绑定），
 *  与 JSON 的 camelCase DTO 不是同一套键。 */
export function toCreateCorrectionBody(
  dto: CreateCorrectionDto,
  attachments: readonly File[],
): CreateCorrectionBody {
  return {
    Attachments: attachments.length > 0 ? [...attachments] : undefined,
    EmployeeId: dto.employeeId,
    Kind: dto.kind,
    DateFrom: dto.dateFrom,
    DateTo: dto.dateTo,
    Reason: dto.reason ?? undefined,
    PunchAtLocal: dto.punchAtLocal ?? undefined,
    PunchKind: dto.punchKind,
    CountAsMakeup: dto.countAsMakeup ?? undefined,
    PunchSide: dto.punchSide,
    PunchId: dto.punchId ?? undefined,
    RequestKind: dto.requestKind,
    LeaveType: dto.leaveType,
    Granularity: dto.granularity,
    StartPart: dto.startPart,
    EndPart: dto.endPart,
    StartLocal: dto.startLocal ?? undefined,
    EndLocal: dto.endLocal ?? undefined,
    StatedDuration: dto.statedDuration ?? undefined,
    StatedUnit: dto.statedUnit,
    ExcusedFlags: dto.excusedFlags,
  };
}

/** 提交前的必填校验，返回 i18n 词条键；空数组即可提交。后端仍会再校验一遍。 */
export function correctionErrors(values: CorrectionFormValues): string[] {
  const errors = payloadErrors(values);
  if (values.reason.trim().length < MIN_CORRECTION_REASON_LENGTH) {
    errors.unshift("App::CorrectionReasonTooShort");
  }
  return errors;
}

/** 只校验载荷，不看理由：自动预览要在 HR 写理由之前就能跑出总计时长。 */
export function payloadErrors(values: CorrectionFormValues): string[] {
  const errors: string[] = [];
  switch (Number(values.kind)) {
    case CORRECTION_KIND.AddPunch:
      if (!values.punchTime) errors.push("App::CorrectionPunchTimeRequired");
      break;
    case CORRECTION_KIND.VoidPunch:
      if (!values.punchId) errors.push("App::CorrectionTargetPunchRequired");
      break;
    case CORRECTION_KIND.AddRequest: {
      if (Number(values.requestKind) === REQUEST_KIND_LEAVE && values.leaveType === "") {
        errors.push("App::CorrectionLeaveTypeRequired");
      }
      if (values.dateTo && values.dateFrom && values.dateTo < values.dateFrom) {
        errors.push("App::CorrectionDateRangeInvalid");
      }
      if (!isHalfDayRequest(values) && (!values.startTime || !values.endTime)) {
        errors.push("App::CorrectionRequestTimeRequired");
      }
      // 单日选「起始日下午」到「截止日上午」时上下午都不覆盖，这张单什么都不做
      if (
        isHalfDayRequest(values) &&
        values.dateFrom === values.dateTo &&
        values.startPart === "1" &&
        values.endPart === "0"
      ) {
        errors.push("App::CorrectionHalfDayRangeInvalid");
      }
      break;
    }
    default:
      if (values.excusedFlags === 0) errors.push("App::CorrectionExcusedFlagsRequired");
      if (values.dateTo && values.dateFrom && values.dateTo < values.dateFrom) {
        errors.push("App::CorrectionDateRangeInvalid");
      }
  }
  return errors;
}

/** 区间覆盖的天数（含首尾）；起止缺失或倒置时返回 0。
 *  按 UTC 相减而不是本地时区：夏令时地区里跨过切换日的那一段会少算或多算一天。 */
export function rangeDayCount(from: string, to: string): number {
  if (!from || !to || to < from) return 0;
  const start = Date.parse(`${from}T00:00:00Z`);
  const end = Date.parse(`${to}T00:00:00Z`);
  if (Number.isNaN(start) || Number.isNaN(end)) return 0;
  return Math.round((end - start) / 86_400_000) + 1;
}

/** 生效中的纠正；作废的仍要在证据区列出，但不算「这天已纠正」。 */
export function activeCorrections(day: DayDto): CorrectionDto[] {
  return (day.corrections ?? []).filter((item) => item.status !== CORRECTION_STATUS.Revoked);
}

export type DayReviewState = "none" | "corrected" | "confirmed";

/**
 * 一天的复核状态。确认只是「看过、数字不动」，不改任何结果，所以只有确认的天不算已纠正；
 * 两者并存时以已纠正为准——数字确实被改过，不能让「确认无误」盖掉这一点。
 */
export function dayReviewState(day: DayDto): DayReviewState {
  const active = activeCorrections(day);
  // 确认排班总与一条确认一起写，本身不算复核：确认被系统撤销后这天要回到未复核，与后端同一口径。
  // 假勤对比的选择是对一张请假时长的口径选择，不是复核这天的异常；一线对账「以系统为准」不改数字
  const changes = active.filter(
    (item) =>
      item.kind !== CORRECTION_KIND.Confirm &&
      item.kind !== CORRECTION_KIND.ConfirmSchedule &&
      item.kind !== CORRECTION_KIND.LeaveDuration &&
      item.kind !== CORRECTION_KIND.KeepSystem,
  );
  if (day.correctionId || changes.length > 0) return "corrected";
  return active.some((item) => item.kind === CORRECTION_KIND.Confirm) ? "confirmed" : "none";
}

export function isCorrected(day: DayDto): boolean {
  return dayReviewState(day) === "corrected";
}

/**
 * 某个指标的显示取值：生效值照常显示，原算值只在与生效值不同时返回，
 * 页面据此决定要不要把原算值划线摆在旁边。没有纠正的天 `raw` 恒为 null。
 */
export function rawIfDiffers(
  effective: number | null | undefined,
  raw: number | null | undefined,
): number | null {
  if (raw === null || raw === undefined) return null;
  return raw === (effective ?? 0) ? null : raw;
}

/** 逐日页四个受判定影响的指标，日历格与表格共用同一份取值口径。 */
export const CORRECTED_METRICS: {
  key: string;
  effective: (day: DayDto) => number | null | undefined;
  raw: (day: DayDto) => number | null | undefined;
}[] = [
  {
    key: "App::DayLateMinutes",
    effective: (day) => day.lateMinutes,
    raw: (day) => day.rawFigures?.lateMinutes,
  },
  {
    key: "App::DayEarlyLeaveMinutes",
    effective: (day) => day.earlyLeaveMinutes,
    raw: (day) => day.rawFigures?.earlyLeaveMinutes,
  },
  {
    key: "App::DayAbsentMinutes",
    effective: (day) => day.absentMinutes,
    raw: (day) => day.rawFigures?.absentMinutes,
  },
  {
    key: "App::DayWorkMinutes",
    effective: (day) => day.totalWorkMinutes,
    raw: (day) => day.rawFigures?.totalWorkMinutes,
  },
];

/** 企微申请的四种状态。照 src/api/models/jcStackAttendanceRequestImportedRequestStatus.ts 抄。 */
export const REQUEST_STATUS_KEYS: Record<number, string> = {
  0: "App::ImportedRequestStatus:Approved",
  1: "App::ImportedRequestStatus:Revoked",
  2: "App::ImportedRequestStatus:Pending",
  3: "App::ImportedRequestStatus:Rejected",
};

/** 只有已通过的单子参与核算，其余三种是复核时的上下文，一律用中性或警示色而不是成功色。 */
export const REQUEST_STATUS_TONE: Record<number, Status> = {
  0: "success",
  1: "neutral",
  2: "warning",
  3: "error",
};

/** 只有这一种状态的申请参与核算，见 `REQUEST_STATUS_KEYS`。 */
export const REQUEST_STATUS_APPROVED = 0;

/** 已通过的排前面，其余保持原序：列表超过三条会折起，撤回后重提的单不能被折进去。 */
export function approvedFirst<T extends { status?: number }>(requests: readonly T[]): T[] {
  return [
    ...requests.filter((request) => request.status === REQUEST_STATUS_APPROVED),
    ...requests.filter((request) => request.status !== REQUEST_STATUS_APPROVED),
  ];
}

/** 应到应走与班次名义区间不一致的成因。弹性班的名义区间是 [最早可到, 最晚该走] 的外包络，
 *  按到岗时间定位后才是这天真正的要求；已通过的假勤则是把区间收窄。两种成因的措辞不能合并，
 *  HR 要的正是这个区分。 */
export type ExpectedWindowCause = "flexible" | "request";

export interface ExpectedWindowShift {
  index: number;
  plannedStartLocal: string;
  plannedEndLocal: string;
  expectedStartLocal: string;
  expectedEndLocal: string;
  cause: ExpectedWindowCause;
  /** 这一段被假勤整段盖满、不要求出勤，说明里不能再写「收窄为 X → X」。 */
  covered: boolean;
}

/**
 * 这天哪几段的应到应走偏离了班次名义区间，以及偏离的成因。
 *
 * 成因只能靠「当天有没有已通过的申请」来分：收窄只有假勤与弹性钳制两个来源，
 * 段上也没有别的字段能指认是哪一种。两者同时成立时按假勤报，它是更具体的那条线索。
 */
export function expectedWindowShifts(day: DayDto): ExpectedWindowShift[] {
  const cause: ExpectedWindowCause = (day.requestDetails ?? []).some(
    (request) => request.status === REQUEST_STATUS_APPROVED,
  )
    ? "request"
    : "flexible";
  const shifts: ExpectedWindowShift[] = [];
  for (const segment of day.segments ?? []) {
    const { plannedStartLocal, plannedEndLocal, expectedStartLocal, expectedEndLocal } = segment;
    if (!plannedStartLocal || !plannedEndLocal || !expectedStartLocal || !expectedEndLocal) continue;
    if (plannedStartLocal === expectedStartLocal && plannedEndLocal === expectedEndLocal) continue;
    shifts.push({
      index: segment.index ?? 0,
      plannedStartLocal,
      plannedEndLocal,
      expectedStartLocal,
      expectedEndLocal,
      cause,
      covered: !hasExpectedWindow(segment),
    });
  }
  return shifts;
}

export interface FoldedVerdict {
  index: number;
  kind: "late" | "earlyLeave";
  /** 折算前的分钟数：迟到侧是到岗延迟，早退侧是提前离开。 */
  minutes: number;
}

/**
 * 判罚被整段折算进旷工的那些段。折算后迟到/早退归零，界面上只剩一个凭空出现的旷工，
 * 读起来像系统算漏了——HR 会去手工补一条纠正「修」一个本来就对的数。
 *
 * 折没折由后端的标志说了算，前端不从数字反推。段上的旷工分钟混着别处来的缺口
 * （没打的卡、无薪的半天），「迟到记 0 而旷工非零」会把宽限内的小延迟也说成折算，
 * 报出一个根本没发生过的判罚。判定门槛也只有后端手上有。
 *
 * 逐段判，不看整天的合计：四段班里只有一段折算时，合计的迟到未必是 0。
 */
export function foldedVerdicts(day: DayDto): FoldedVerdict[] {
  const folded: FoldedVerdict[] = [];
  for (const segment of day.segments ?? []) {
    const index = segment.index ?? 0;
    if (segment.lateFoldedIntoAbsence) {
      folded.push({ index, kind: "late", minutes: segment.arrivalDelayMinutes ?? 0 });
    }
    if (segment.earlyLeaveFoldedIntoAbsence) {
      folded.push({ index, kind: "earlyLeave", minutes: segment.departureAdvanceMinutes ?? 0 });
    }
  }
  return folded;
}

const DAY_KIND_SCHEDULED_WORKDAY = 0;

/**
 * 这天没有段时，该说它是什么。
 *
 * 段只在核算过的天才存在，所以「没有段」同时覆盖三种完全不同的情形，而 HR 的下一步也完全不同：
 * 休息日什么都不用做、未到核算时点等着就行、核算失败要去查。一律说成「这天没有排班」把三条路
 * 都堵死了，还会让人以为排班漏生成——实测排了班未核算的天，抽屉表头写着班次、正文却说没有排班。
 *
 * 返回词条 key；调用方自己 `L()`。
 */
export function noSegmentsReasonKey(
  day: DayDto,
  dayKindKeys: Record<number, string>,
  calculatedReasonKeys: Record<number, string>,
): string | undefined {
  const kind = day.kind ?? DAY_KIND_SCHEDULED_WORKDAY;
  if (kind !== DAY_KIND_SCHEDULED_WORKDAY) return dayKindKeys[kind];
  // 全勤推定的工作日核算后本就没有段（不看打卡），不是「没有排班」
  if (isPresumedPresent(day.settlementMode)) return "App::DayPresumedPresent";
  if (!day.calculated) return calculatedReasonKeys[day.calculatedReason ?? 0];
  return undefined;
}

/** 应到应走是不是零宽。零宽表示这天一分钟出勤都不要求——实测成因是被已通过的假勤盖满
 *  （2026-08 弹性班零打卡的 255 天里 145 天零宽，145 天全部有假勤覆盖、旷工为 0）。
 *  它不是异常，但渲染成「18:30–18:30」这样的时间段毫无意义。
 *  起点晚于终点同样算零宽：没重算过的日子里，固定班被盖满的段存的是倒挂区间（17:30–08:00）。
 *  `*Local` 是同一格式的本地墙钟字符串，按字典序比较即按时间比较。 */
export function hasExpectedWindow(segment: {
  expectedStartLocal?: string;
  expectedEndLocal?: string;
}): boolean {
  const { expectedStartLocal, expectedEndLocal } = segment;
  return Boolean(expectedStartLocal && expectedEndLocal && expectedStartLocal < expectedEndLocal);
}
