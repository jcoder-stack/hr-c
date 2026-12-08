import type { QueryClient } from "@tanstack/react-query";
import { getGetApiAttendancePeriodsCodeBulkExcuseSummaryQueryKey } from "@/api/endpoints/bulk-excuse/bulk-excuse";
import { getGetApiAttendanceCorrectionsQueryKey } from "@/api/endpoints/correction/correction";
import { getGetApiAttendanceIssuesQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeQueryKey } from "@/api/endpoints/period/period";
import type {
  JcStackAttendanceCorrectionBulkExcusePreviewDto as PreviewDto,
  JcStackAttendanceCorrectionBulkExcuseSkipDto as SkipDto,
  JcStackAttendanceCorrectionBulkExcuseSkipReason as SkipReason,
} from "@/api/models";

/** 照后端 BulkExcuseSkipReason；数组顺序即预览里的列出顺序。 */
export const SKIP_REASONS: readonly SkipReason[] = [0, 1];

export const SKIP_REASON_KEYS: Record<SkipReason, string> = {
  0: "App::BulkExcuse:Skip:NoLongerAbsent",
  1: "App::BulkExcuse:Skip:AlreadyConcluded",
};

/** 经 `/api/export` 下载豁免表；考勤组不选即全部。 */
export function bulkExcuseExportUrl(code: string, attendanceGroupIds: readonly string[]): string {
  const params = new URLSearchParams({ kind: "bulk-excuse", code });
  for (const id of attendanceGroupIds) params.append("attendanceGroupIds", id);
  return `/api/export?${params.toString()}`;
}

/** 跳过的天按原因分组，按原因顺序列出，没有的原因不占一行。 */
export function groupSkips(skipped: readonly SkipDto[]): Array<{ reason: SkipReason; items: SkipDto[] }> {
  return SKIP_REASONS.map((reason) => ({ reason, items: skipped.filter((skip) => skip.reason === reason) })).filter(
    (group) => group.items.length > 0,
  );
}

/** 能否正式导入：预览的必须是当前这份文件、没有任何错误（整份拒绝）、且确实有天要豁免。 */
export function canImport(preview: PreviewDto | null, previewedFile: File | null, file: File | null): boolean {
  if (preview === null || file === null || previewedFile !== file) return false;
  return (preview.errors ?? []).length === 0 && (preview.days ?? 0) > 0;
}

/** 豁免后工作台、异常与纠正列表都会变；重算是异步的，这里只让它们重新拉一次。 */
export function invalidateAfterBulkExcuse(queryClient: QueryClient, code: string) {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendancePeriodsCodeBulkExcuseSummaryQueryKey(code) }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceCorrectionsQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getGetApiAttendanceIssuesQueryKey() }),
  ]);
}
