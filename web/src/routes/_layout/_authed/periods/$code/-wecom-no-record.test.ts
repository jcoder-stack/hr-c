import { QueryClient } from "@tanstack/react-query";
import { describe, expect, it } from "vitest";
import { getGetApiAttendanceIssuesByEmployeeQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeCloseReadinessQueryKey } from "@/api/endpoints/period/period";
import {
  getGetApiAttendancePeriodsCodeWecomNoRecordsQueryKey,
  getGetApiAttendancePeriodsCodeWecomNoRecordsSummaryQueryKey,
} from "@/api/endpoints/we-com-no-record/we-com-no-record";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import {
  invalidateNoRecords,
  NO_RECORD_STATE,
  noRecordSpans,
  spanText,
  unwrittenText,
  worklistNoRecordVisible,
} from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";

describe("spanText", () => {
  it.each([
    ["2026-11-04", "2026-11-06", false, "11-04～11-06"],
    ["2026-11-04", "2026-11-04", false, "11-04"],
    ["2026-11-04", "2026-11-20", true, "11-04 起"],
    ["2026-11-20", "2026-11-20", true, "11-20 起"],
  ])("%s to %s, ongoing %s", (from, to, ongoing, text) => {
    expect(spanText(from, to, ongoing, (date) => `${date} 起`)).toBe(text);
  });
});

describe("unwrittenText", () => {
  it.each([
    [[], "—"],
    [
      [
        { date: "2026-11-04", timeLocal: "2026-11-04T07:52:00" },
        { date: "2026-11-04", timeLocal: "2026-11-04T20:01:00" },
      ],
      "11-04 07:52、20:01",
    ],
    [
      [
        { date: "2026-11-04", timeLocal: "2026-11-04T20:01:00" },
        { date: "2026-11-05", timeLocal: "2026-11-05T08:00:00" },
      ],
      "11-04 20:01；11-05 08:00",
    ],
    // 夜班跨零点的卡归前一天，要看得出是次日的时刻
    [[{ date: "2026-11-04", timeLocal: "2026-11-05T00:10:00" }], "11-04 00:10+1"],
  ])("%j", (punches, text) => {
    expect(unwrittenText(punches)).toBe(text);
  });
});

describe("noRecordSpans", () => {
  const day = (date: string, from?: string, to?: string, ongoing = false): DayDto => ({
    date,
    weComNoRecord: from ? { from, to, ongoing } : undefined,
  });

  it("gives one entry per span, however many days it has", () => {
    const days = [
      day("2026-11-03"),
      day("2026-11-04", "2026-11-04", "2026-11-05"),
      day("2026-11-05", "2026-11-04", "2026-11-05"),
      day("2026-11-16", "2026-11-16", "2026-11-17", true),
      day("2026-11-17", "2026-11-16", "2026-11-17", true),
    ];
    expect(noRecordSpans(days)).toEqual([
      { from: "2026-11-04", to: "2026-11-05", ongoing: false },
      { from: "2026-11-16", to: "2026-11-17", ongoing: true },
    ]);
  });

  it("is empty when only unwritten punches are present", () => {
    expect(noRecordSpans([{ date: "2026-11-04", unwrittenPunchTimesLocal: ["2026-11-04T08:00:00"] }])).toEqual([]);
  });
});

describe("worklistNoRecordVisible", () => {
  it.each([
    [undefined, false],
    [0, false],
    [1, true],
  ])("people %s -> %s", (people, visible) => {
    expect(worklistNoRecordVisible(people)).toBe(visible);
  });
});

describe("invalidateNoRecords", () => {
  it("marks every entry that carries no-record data of the period as stale", async () => {
    const client = new QueryClient();
    const stale = [
      getGetApiAttendancePeriodsCodeWecomNoRecordsQueryKey("2026-11", { state: NO_RECORD_STATE.Confirmed }),
      getGetApiAttendancePeriodsCodeWecomNoRecordsSummaryQueryKey("2026-11"),
      getGetApiAttendancePeriodsCodeCloseReadinessQueryKey("2026-11"),
      getGetApiAttendanceIssuesByEmployeeQueryKey({ IncludeWeComNoRecord: true }),
    ];
    const other = getGetApiAttendancePeriodsCodeWecomNoRecordsSummaryQueryKey("2026-10");
    for (const key of [...stale, other]) client.setQueryData(key, {});

    await invalidateNoRecords(client, "2026-11");

    expect(stale.map((key) => client.getQueryState(key)?.isInvalidated)).toEqual([true, true, true, true]);
    expect(client.getQueryState(other)?.isInvalidated).toBe(false);
  });
});
