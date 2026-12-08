import { createFileRoute } from "@tanstack/react-router";
import { z } from "zod";
import { requirePermission } from "@/auth";
import { AttendancePermissions } from "@/permissions";
import { EmployeePeriodView } from "@/routes/_layout/_authed/periods/$code/-employee-period-view";

/** 异常列表的「当日详情」带着日期跳进来，进页面直接打开那天的当日详情抽屉。 */
const employeeDaysSearchSchema = z.object({ date: z.string().optional() });

export const Route = createFileRoute("/_layout/_authed/periods/$code/employees/$employeeId")({
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  validateSearch: employeeDaysSearchSchema,
  component: EmployeeDaysPage,
});

function EmployeeDaysPage() {
  const { code, employeeId } = Route.useParams();
  const { date } = Route.useSearch();
  return <EmployeePeriodView code={code} employeeId={employeeId} initialDate={date} />;
}
