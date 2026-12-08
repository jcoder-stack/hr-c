import { describe, expect, it } from "vitest";
import type {
  JcStackAttendanceCorrectionCorrectionDto as CorrectionDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import {
  canConfirmDay,
  canRevokeConfirmations,
  canSubmitConfirm,
  reviewProgressParts,
  systemRevokeReason,
} from "./confirm-review";
import { CORRECTION_KIND, CORRECTION_STATUS, dayReviewState, isCorrected } from "./corrections";
import { pendingReviewCount } from "./confirm-review";

const active = (kind: number): CorrectionDto => ({
  id: `c-${kind}`,
  kind: kind as CorrectionDto["kind"],
  status: CORRECTION_STATUS.Active,
});

const day = (issueFlags: number, ...corrections: CorrectionDto[]): DayDto => ({
  issueFlags: issueFlags as DayDto["issueFlags"],
  corrections,
});

describe("dayReviewState", () => {
  it("只有确认是已确认（不算已纠正），纠正与确认并存显示已纠正，作废的确认不算", () => {
    const confirmed = day(4, active(CORRECTION_KIND.Confirm));
    expect(dayReviewState(confirmed)).toBe("confirmed");
    expect(isCorrected(confirmed)).toBe(false);
    expect(dayReviewState(day(4, active(CORRECTION_KIND.Confirm), active(CORRECTION_KIND.AddPunch)))).toBe(
      "corrected",
    );
    const revoked = { ...active(CORRECTION_KIND.Confirm), status: CORRECTION_STATUS.Revoked };
    expect(dayReviewState(day(4, revoked))).toBe("none");
  });
});

describe("确认排班", () => {
  it("与确认一起才算已确认；只剩确认排班（确认被系统撤销）时回到未复核", () => {
    expect(dayReviewState(day(1, active(CORRECTION_KIND.ConfirmSchedule), active(CORRECTION_KIND.Confirm)))).toBe("confirmed");
    expect(dayReviewState(day(1, active(CORRECTION_KIND.ConfirmSchedule)))).toBe("none");
  });
});

describe("假勤对比的选择", () => {
  it("选的是请假时长的口径，不算这天已纠正", () => {
    expect(dayReviewState(day(1, active(CORRECTION_KIND.LeaveDuration)))).toBe("none");
  });
});

describe("pendingReviewCount", () => {
  it("班次与打卡不符的天也算待复核", () => {
    expect(pendingReviewCount([day(32), day(4), day(1), day(0)])).toBe(3);
  });
});

describe("canConfirmDay", () => {
  it("有异常且未复核才给单天确认；没有异常、已纠正或已确认的天不给", () => {
    expect(canConfirmDay(day(4))).toBe(true);
    expect(canConfirmDay(day(0))).toBe(false);
    expect(canConfirmDay(day(4, active(CORRECTION_KIND.ExcuseDay)))).toBe(false);
    expect(canConfirmDay(day(4, active(CORRECTION_KIND.Confirm)))).toBe(false);
  });
});

describe("canSubmitConfirm", () => {
  it("理由（去掉首尾空白）够 5 字且有可确认的日子才放行", () => {
    expect(canSubmitConfirm("四个字啊", 3)).toBe(false);
    expect(canSubmitConfirm("    ab   ", 3)).toBe(false);
    expect(canSubmitConfirm("已与员工核实", 0)).toBe(false);
    expect(canSubmitConfirm("已与员工核实", 1)).toBe(true);
  });
});

describe("reviewProgressParts", () => {
  it("确认天数是已复核的一部分，单独标出不重复累加；全部复核完才算 done", () => {
    expect(reviewProgressParts(8, 2, 10)).toEqual({ reviewed: 8, total: 10, confirmed: 2, done: false });
    expect(reviewProgressParts(10, 3, 10).done).toBe(true);
    expect(reviewProgressParts(0, 0, 0).done).toBe(false);
  });
});

describe("systemRevokeReason", () => {
  const revokedConfirm = (revokedBy: string | null): CorrectionDto => ({
    kind: CORRECTION_KIND.Confirm,
    status: CORRECTION_STATUS.Revoked,
    revokedBy,
    revokedReason: "判定已变化（确认时：缺下班卡；现在：无异常），确认失效",
  });

  it("只有系统作废（没有作废人）的确认返回理由", () => {
    expect(systemRevokeReason(revokedConfirm(null))).toBe("判定已变化（确认时：缺下班卡；现在：无异常），确认失效");
    expect(systemRevokeReason(revokedConfirm("user-1"))).toBeNull();
    expect(systemRevokeReason({ ...revokedConfirm(null), kind: CORRECTION_KIND.AddPunch })).toBeNull();
    expect(systemRevokeReason({ kind: CORRECTION_KIND.Confirm, status: CORRECTION_STATUS.Active })).toBeNull();
  });
});

describe("canRevokeConfirmations", () => {
  it("有一天带生效的确认就给批量撤销（与纠正并存也算），没有确认或确认已作废时不给", () => {
    const revoked = { ...active(CORRECTION_KIND.Confirm), status: CORRECTION_STATUS.Revoked };
    expect(canRevokeConfirmations([day(4), day(4, active(CORRECTION_KIND.Confirm))])).toBe(true);
    expect(
      canRevokeConfirmations([day(4, active(CORRECTION_KIND.Confirm), active(CORRECTION_KIND.AddPunch))]),
    ).toBe(true);
    expect(canRevokeConfirmations([])).toBe(false);
    expect(canRevokeConfirmations([day(4), day(4, active(CORRECTION_KIND.ExcuseDay))])).toBe(false);
    expect(canRevokeConfirmations([day(4, revoked)])).toBe(false);
  });
});
