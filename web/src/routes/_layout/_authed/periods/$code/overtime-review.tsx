import { createFileRoute, redirect } from "@tanstack/react-router";
import { z } from "zod";

/** 加班明细并进了一线工作台的加班标签，带来的日期与人一并转过去。 */
export const Route = createFileRoute("/_layout/_authed/periods/$code/overtime-review")({
  validateSearch: z.object({ date: z.string().optional().catch(undefined), filter: z.string().optional().catch(undefined) }),
  beforeLoad: ({ params, search }) => {
    throw redirect({
      to: "/periods/$code/frontline",
      params: { code: params.code },
      search: { tab: "overtime", date: search.date, filter: search.filter },
      replace: true,
    });
  },
});
