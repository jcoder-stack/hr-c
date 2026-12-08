import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import type { QueryClient } from "@tanstack/react-query";
import { TriangleAlert } from "lucide-react";
import {
  getGetApiAttendanceHolidayCalendarsNextYearStatusQueryKey,
  useGetApiAttendanceHolidayCalendarsNextYearStatus,
} from "@/api/endpoints/holiday-calendar-status/holiday-calendar-status";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { AttendancePermissions } from "@/permissions";
import { nextYearCalendarNotice } from "@/routes/_layout/_authed/holiday-calendars/-next-year-status";

export interface LocalizedNextYearNotice {
  title: string;
  message: string;
  variant: "default" | "destructive";
}

/** 改动日历（建、删、启停、设默认、改条目）后调用。状态接口的 key 与列表 key 是两条不同的路径，
 *  按列表前缀失效碰不到它。 */
export function invalidateNextYearStatus(queryClient: QueryClient) {
  return queryClient.invalidateQueries({
    queryKey: getGetApiAttendanceHolidayCalendarsNextYearStatusQueryKey(),
  });
}

/** 下一年日历未就绪的提示，已本地化；不该提示、无权读取或请求失败时为 null。
 *
 *  这条只是提醒，取不到就不说话：不弹错误，也不重试。后端在 HolidayCalendars 与 Periods
 *  任一读权限下都放行，两样都没有就不发请求，免得白挨一个 403。 */
export function useNextYearCalendarNotice(): LocalizedNextYearNotice | null {
  const L = useLocalization();
  const can = usePermissionChecker();
  const allowed =
    can(AttendancePermissions.HolidayCalendars.Default) || can(AttendancePermissions.Periods.Default);
  const query = useGetApiAttendanceHolidayCalendarsNextYearStatus({
    query: { enabled: allowed, retry: false, staleTime: 5 * 60_000 },
  });
  if (!allowed || query.isError) return null;

  const notice = nextYearCalendarNotice(query.data);
  if (!notice) return null;
  const args = notice.reasonKey ? [...notice.args, L(notice.reasonKey)] : notice.args;
  return {
    title: L("App::NextYearCalendar:Title", notice.args[0] ?? ""),
    message: L(notice.messageKey, ...args),
    variant: notice.level === "warning" ? "destructive" : "default",
  };
}

/** 【节假日日历】列表页顶部的版本：人已经在日历页上，不再给跳转入口。 */
export function NextYearCalendarNotice() {
  const notice = useNextYearCalendarNotice();
  if (!notice) return null;
  return (
    <Alert variant={notice.variant}>
      <TriangleAlert width={16} height={16} />
      <AlertTitle>{notice.title}</AlertTitle>
      <AlertDescription>{notice.message}</AlertDescription>
    </Alert>
  );
}
