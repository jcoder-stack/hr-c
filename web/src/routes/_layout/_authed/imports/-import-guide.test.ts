import type { JcStackAttendanceImportImportKind } from "@/api/models";
import { describe, expect, it } from "vitest";
import { importNextStep, scheduleRecalculationNotice } from "@/routes/_layout/_authed/imports/-import-guide";
import { IMPORT_BATCH_STATUS, IMPORT_KIND } from "@/routes/_layout/_authed/imports/-imports";

const periods = [
  { code: "2026-10", isClosed: true },
  { code: "2026-11", isClosed: false },
];
const batch = (kind: number, extra: Record<string, unknown> = {}) => ({
  kind: kind as JcStackAttendanceImportImportKind,
  status: IMPORT_BATCH_STATUS.Imported,
  dryRun: false,
  periods,
  ...extra,
});

describe("importNextStep", () => {
  it.each([
    ["打卡要重算", IMPORT_KIND.Punch, true, "recalculate"],
    ["请假要重算", IMPORT_KIND.Leave, true, "recalculate"],
    ["花名册要重算", IMPORT_KIND.HrRoster, true, "recalculate"],
    ["加班申请只要重新汇总", IMPORT_KIND.Overtime, true, "summarize"],
    ["文员表只要重新汇总", IMPORT_KIND.FrontlineSheet, true, "summarize"],
    ["排班表已自动重算", IMPORT_KIND.Schedule, true, "autoRecalculated"],
    ["排班表没有重算权限要找人", IMPORT_KIND.Schedule, false, "recalculateByOthers"],
  ])("%s", (_, kind, canRecalculate, action) => {
    const step = importNextStep(batch(kind), canRecalculate);
    expect(step).toEqual({ action, openCodes: ["2026-11"], closedCodes: ["2026-10"] });
  });

  it.each([
    ["试运行", { dryRun: true }],
    ["失败", { status: IMPORT_BATCH_STATUS.Failed }],
    ["已撤回", { status: IMPORT_BATCH_STATUS.RolledBack }],
    ["不落到任何周期", { periods: [] }],
    ["后端没给周期", { periods: undefined }],
  ])("%s没有下一步", (_, extra) => {
    expect(importNextStep(batch(IMPORT_KIND.Punch, extra), true)).toBeNull();
  });
});

describe("scheduleRecalculationNotice", () => {
  it.each([
    ["没有重算权限", { recalculationNotPermitted: true, recalculatingEmployees: null }, "App::ScheduleImport:NotRecalculated", "warning"],
    ["有人入队", { recalculatingEmployees: 3 }, "App::ScheduleImport:Recalculating", "success"],
    ["全在今天之后", { recalculatingEmployees: 0 }, "App::ScheduleImport:AllFuture", "success"],
  ])("%s", (_, input, key, tone) => {
    expect(scheduleRecalculationNotice(input)).toMatchObject({ key, tone });
  });

  it("不是排班表时不提示", () => {
    expect(scheduleRecalculationNotice({ recalculatingEmployees: null })).toBeNull();
  });
});
