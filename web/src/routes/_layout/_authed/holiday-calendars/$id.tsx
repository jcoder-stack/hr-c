import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useGetApiAttendanceHolidayCalendarsId } from "@/api/endpoints/holiday-calendar/holiday-calendar";
import { requirePermission } from "@/auth";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import { HolidayCalendarEditor } from "@/routes/_layout/_authed/holiday-calendars/-calendar-view";
import { statutoryNotAdoptedKey } from "@/routes/_layout/_authed/holiday-calendars/-calendar";

export const Route = createFileRoute("/_layout/_authed/holiday-calendars/$id")({
  beforeLoad: requirePermission(AttendancePermissions.HolidayCalendars.Default),
  component: HolidayCalendarPage,
});

function HolidayCalendarPage() {
  const L = useLocalization();
  const { id } = Route.useParams();
  const query = useGetApiAttendanceHolidayCalendarsId(id);
  const calendar = query.data;

  return (
    <section className="space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::HolidayCalendar:Maintain")}</h1>
          <p className="text-sm text-muted-foreground">
            {[calendar?.name, calendar?.year].filter(Boolean).join(" · ")}
          </p>
        </div>
        <Link
          to="/holiday-calendars"
          className="text-sm text-muted-foreground underline-offset-4 hover:underline"
        >
          {L("App::BackToHolidayCalendars")}
        </Link>
      </div>

      {/* 已发布而未采用的提示比「空日历」更具体，出现时顶替它，免得叠两条。
          空的默认日历排出来的班和配置正确时长得一模一样，只有到了那一年才会发现春节被当成工作日。
          列表上的「空」徽章供扫，这句话说清后果——HR 是为了修它才点进这一页的。 */}
      {calendar?.statutoryNotAdopted === true ? (
        <Alert>
          <AlertDescription>
            {L(statutoryNotAdoptedKey(calendar.entries?.length ?? 0), String(calendar.year ?? ""))}
          </AlertDescription>
        </Alert>
      ) : calendar?.isDefault === true && (calendar.entries?.length ?? 0) === 0 ? (
        <Alert>
          <AlertDescription>
            {L("App::CalendarEmptyDefaultHint", String(calendar.year ?? ""))}
          </AlertDescription>
        </Alert>
      ) : null}

      {query.isError ? (
        <FormErrorSummary errors={[L("Crud:OperationFailed")]} />
      ) : calendar === undefined ? (
        <Skeleton className="h-96 rounded-xl" />
      ) : (
        // 本地攒改动的编辑器只在拿到日历后挂载：初始条目是 useState 的初值，后到的数据不会补进去
        <HolidayCalendarEditor key={calendar.id} calendar={calendar} />
      )}
    </section>
  );
}
