import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useState } from "react";
import { requirePermission } from "@/auth";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import { AdjustedRequestsTab } from "@/routes/_layout/_authed/periods/$code/-adjusted-requests-tab";
import { LeaveComparisonTab, useLeaveComparisonPending } from "@/routes/_layout/_authed/periods/$code/-leave-comparison-tab";

export const Route = createFileRoute("/_layout/_authed/periods/$code/leave-review")({
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: LeaveReviewPage,
});

type ReviewTab = "single" | "adjusted";

function PendingBadge(props: { count: number | undefined }) {
  return props.count ? (
    <StatusBadge status="warning" className="tabular-nums">
      {props.count}
    </StatusBadge>
  ) : null;
}

function LeaveReviewPage() {
  const L = useLocalization();
  const { code } = Route.useParams();
  const pending = useLeaveComparisonPending(code);
  const [tab, setTab] = useState<ReviewTab>("single");

  return (
    <section className="space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::LeaveComparison:Title")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">{code}</p>
          <p className="mt-1 max-w-3xl text-sm text-muted-foreground">{L("App::LeaveComparison:Hint")}</p>
        </div>
        <Link to="/periods/$code" params={{ code }} className="text-sm text-muted-foreground underline-offset-4 hover:underline">
          {L("App::BackToWorkbench")}
        </Link>
      </div>

      <Tabs value={tab} onValueChange={(value) => setTab(value as ReviewTab)}>
        <TabsList variant="line">
          <TabsTrigger value="single" className="gap-1.5">
            {L("App::LeaveComparison:SingleDay")}
            <PendingBadge count={pending} />
          </TabsTrigger>
          <TabsTrigger value="adjusted">{L("App::LeaveComparison:Adjusted")}</TabsTrigger>
        </TabsList>
        <TabsContent value="single">
          <LeaveComparisonTab code={code} />
        </TabsContent>
        <TabsContent value="adjusted">
          <AdjustedRequestsTab code={code} />
        </TabsContent>
      </Tabs>
    </section>
  );
}
