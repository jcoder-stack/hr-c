import type { QueryClient } from "@tanstack/react-query";
import { getGetApiAttendanceCorrectionsQueryKey } from "@/api/endpoints/correction/correction";
import { getGetApiAttendancePeriodsCodeBulkMakeupSummaryQueryKey } from "@/api/endpoints/bulk-makeup/bulk-makeup";
import { getGetApiAttendanceIssuesQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeQueryKey } from "@/api/endpoints/period/period";
import type {
  JcStackAttendanceCorrectionBulkMakeupCategory as Category,
  JcStackAttendanceCorrectionBulkMakeupPreviewDto as PreviewDto,
  JcStackAttendanceCorrectionBulkMakeupSkipDto as SkipDto,
  JcStackAttendanceCorrectionBulkMakeupSkipReason as SkipReason,
} from "@/api/models";
import { invalidateNoRecords } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";

/** 照后端 BulkMakeupCategory；数组顺序即导出与对话框的列出顺序。 */
export const BULK_MAKEUP_CATEGORY = {
  WeComNoRecord: 0,
  AllMissing: 1,
  MissingCheckIn: 2,
  MissingCheckOut: 3,
} as const satisfies Record<string, Category>;

export const BULK_MAKEUP_CATEGORIES: readonly Category[] = [0, 1, 2, 3];

export const CATEGORY_KEYS: Record<Category, string> = {
  0: "App::BulkMakeup:Category:WeComNoRecord",
  1: "App::BulkMakeup:Category:AllMissing",
  2: "App::BulkMakeup:Category:MissingCheckIn",
  3: "App::BulkMakeup:Category:MissingCheckOut",
};

export const SKIP_REASONS: readonly SkipReason[] = [0, 1, 2, 3];

export const SKIP_REASON_KEYS: Record<SkipReason, string> = {
  0: "App::BulkMakeup:Skip:DayNotListed",
  1: "App::BulkMakeup:Skip:PunchedSinceExport",
  2: "App::BulkMakeup:Skip:NoLongerMissing",
  3: "App::BulkMakeup:Skip:SameMinute",
};

/** 实际要导出的分类。从企微无打卡记录页打开时锁定为那一类，勾选状态不参与。 */
export function exportCategories(locked: boolean, selected: readonly Category[]): Category[] {
  if (locked) return [BULK_MAKEUP_CATEGORY.WeComNoRecord];
  return BULK_MAKEUP_CATEGORIES.filter((category) => selected.includes(category));
}

/** 经 `/api/export` 下载补卡表；一类都没选时返回 null——后端把空分类当成「全部」，不能放行。 */
export function bulkMakeupExportUrl(
  code: string,
  categories: readonly Category[],
  attendanceGroupIds: readonly string[],
): string | null {
  if (categories.length === 0) return null;
  const params = new URLSearchParams({ kind: "bulk-makeup", code });
  for (const category of categories) params.append("categories", String(category));
  for (const id of attendanceGroupIds) params.append("attendanceGroupIds", id);
  return `/api/export?${params.toString()}`;
}

/** 跳过的卡按原因分组，按原因顺序列出，没有的原因不占一行。 */
export function groupSkips(skipped: readonly SkipDto[]): Array<{ reason: SkipReason; items: SkipDto[] }> {
  return SKIP_REASONS.map((reason) => ({ reason, items: skipped.filter((skip) => skip.reason === reason) })).filter(
    (group) => group.items.length > 0,
  );
}

/** 能否正式导入：预览的必须是当前这份文件、没有任何错误（整份拒绝）、且确实有卡要补。 */
export function canImport(preview: PreviewDto | null, previewedFile: File | null, file: File | null): boolean {
  if (preview === null || file === null || previewedFile !== file) return false;
  return (preview.errors ?? []).length === 0 && (preview.cards ?? 0) > 0;
}

/** 补卡后工作台、企微无打卡记录与纠正列表都会变；重算是异步的，这里只让它们重新拉一次。 */
export function invalidateAfterBulkMakeup(queryClient: QueryClient, code: string) {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeBulkMakeupSummaryQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceCorrectionsQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceIssuesQueryKey() }),
    invalidateNoRecords(queryClient, code),
  ]);
}
