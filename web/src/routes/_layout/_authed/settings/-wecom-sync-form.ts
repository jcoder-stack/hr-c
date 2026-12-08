import { z } from "zod";
import type {
  JcStackAttendanceSyncUpdateWeComSyncSettingsInput,
  JcStackAttendanceSyncWeComSyncSettingsDto,
} from "@/api/models";
import {
  putApiAttendanceWecomSyncSettingsBody,
  putApiAttendanceWecomSyncSettingsBodyApprovalMonthsAroundMax,
  putApiAttendanceWecomSyncSettingsBodyApprovalMonthsAroundMin,
} from "@/api/schemas/we-com-sync/we-com-sync";
import {
  APPROVAL_FIELDS,
  type ApprovalFieldKey,
} from "@/routes/_layout/_authed/settings/-approval-fields";

export interface WeComSyncFormValues {
  corpId: string;
  /** 只在 HR 重新输入时才有值；后端从不回传密钥，界面也不回显。 */
  appSecret: string;
  /** `yyyy-MM-dd`，空串表示未设置。 */
  syncFrom: string;
  /** 各审批字段取自哪些控件 ID；保存时原样带回，未读取控件也不丢。 */
  approvalFields: Record<ApprovalFieldKey, string[]>;
  /** 周期全量同步的假勤范围：周期前后各几个月，0 为只同步当月。 */
  approvalMonthsAround: number;
  /** 每天自动同步的时间点，逗号分隔的 HH:mm；空串即不自动同步。 */
  autoSyncTimes: string;
}

const TIME_OF_DAY = /^([01]\d|2[0-3]):[0-5]\d$/;

/** 把 HR 填的时间点拆成列表：中英文逗号、顿号、空格都当分隔；有一项不是 HH:mm 就整体不认，返回 null。 */
export function parseAutoSyncTimes(text: string): string[] | null {
  const parts = text.split(/[,，、\s]+/).filter((part) => part !== "");
  return parts.every((part) => TIME_OF_DAY.test(part)) ? [...new Set(parts)].sort() : null;
}

export function toValues(dto: JcStackAttendanceSyncWeComSyncSettingsDto): WeComSyncFormValues {
  return {
    corpId: dto.corpId ?? "",
    appSecret: "",
    syncFrom: dto.syncFrom ?? "",
    approvalFields: Object.fromEntries(
      APPROVAL_FIELDS.map(({ key }) => [key, dto.approvalFields?.[key] ?? []]),
    ) as Record<ApprovalFieldKey, string[]>,
    // 后端总会返回；万一缺了留空让 HR 自己填，前端不替它选一个范围
    approvalMonthsAround: dto.approvalMonthsAround ?? Number.NaN,
    autoSyncTimes: (dto.autoSyncTimes ?? []).join(", "),
  };
}

/** 密钥留空表示不修改，所以不发送该字段；开始同步日期清空则发 null 以便后端清除。 */
export function toInput(value: WeComSyncFormValues): JcStackAttendanceSyncUpdateWeComSyncSettingsInput {
  const secret = value.appSecret.trim();
  return {
    corpId: value.corpId.trim(),
    appSecret: secret === "" ? undefined : secret,
    syncFrom: value.syncFrom === "" ? null : value.syncFrom,
    approvalFields: value.approvalFields,
    approvalMonthsAround: value.approvalMonthsAround,
    autoSyncTimes: parseAutoSyncTimes(value.autoSyncTimes) ?? [],
  };
}

/** 以生成的 body schema 为基底：字段在表单里恒有值，故收紧成非空类型；保存允许逐项填写，不要求齐全。 */
export function createWeComSyncSchema(L: (key: string) => string) {
  return putApiAttendanceWecomSyncSettingsBody
    .extend({
      corpId: z.string(),
      appSecret: z.string(),
      syncFrom: z.union([z.literal(""), z.iso.date()]),
      approvalMonthsAround: z
        .number()
        .int()
        .min(putApiAttendanceWecomSyncSettingsBodyApprovalMonthsAroundMin)
        .max(putApiAttendanceWecomSyncSettingsBodyApprovalMonthsAroundMax),
      autoSyncTimes: z.string().refine((text) => parseAutoSyncTimes(text) !== null, {
        message: L("App::WeComSyncAutoTimesInvalid"),
      }),
      approvalFields: z.object(
        Object.fromEntries(APPROVAL_FIELDS.map(({ key }) => [key, z.array(z.string())])) as Record<
          ApprovalFieldKey,
          z.ZodArray<z.ZodString>
        >,
      ),
    });
}
