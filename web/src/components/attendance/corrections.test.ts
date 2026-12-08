import { describe, expect, it } from "vitest";
import type { JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto } from "@/api/models";
import {
  CORRECTION_KIND,
  MAX_CORRECTION_ATTACHMENT_BYTES,
  REQUEST_STATUS_APPROVED,
  activeCorrections,
  approvedFirst,
  correctionErrors,
  emptyCorrectionForm,
  expectedWindowShifts,
  foldedVerdicts,
  hasExpectedWindow,
  isCorrected,
  noSegmentsReasonKey,
  payloadErrors,
  rangeDayCount,
  rawIfDiffers,
  toCreateCorrectionDto,
  type CorrectionFormValues,
  validateAttachments,
} from "./corrections";
import { SETTLEMENT_MODE } from "./settlement-mode";

const DATE = "2026-08-03";
const EMPLOYEE = "11111111-2222-3333-4444-555555555555";

function form(overrides: Partial<CorrectionFormValues> = {}): CorrectionFormValues {
  return { ...emptyCorrectionForm(DATE), reason: "设备故障未打卡", ...overrides };
}

describe("validateAttachments", () => {
  const png = { name: "a.png", size: 1024, type: "image/png" };

  it("接受白名单内的文件，超过 5 个只报一条数量错，逐个报出超大与类型不符的文件", () => {
    expect(validateAttachments([png])).toEqual([]);
    expect(validateAttachments(Array.from({ length: 6 }, () => png))).toEqual([
      { key: "App::CorrectionAttachmentTooMany" },
    ]);
    expect(
      validateAttachments([
        { name: "big.pdf", size: MAX_CORRECTION_ATTACHMENT_BYTES + 1, type: "application/pdf" },
        { name: "evil.exe", size: 10, type: "application/x-msdownload" },
      ]),
    ).toEqual([
      { key: "App::CorrectionAttachmentTooLarge", fileName: "big.pdf" },
      { key: "App::CorrectionAttachmentBadType", fileName: "evil.exe" },
    ]);
  });
});

describe("toCreateCorrectionDto", () => {
  it("请假勾了按半天就按半天发、不带时刻；默认按时刻发、不带半天", () => {
    const halfDay = toCreateCorrectionDto(
      EMPLOYEE,
      DATE,
      form({ kind: String(CORRECTION_KIND.AddRequest), granularity: "1", startTime: "09:00", leaveType: "2" }),
    );
    expect(halfDay.granularity).toBe(1);
    expect(halfDay.startLocal).toBeUndefined();

    const timed = toCreateCorrectionDto(
      EMPLOYEE,
      DATE,
      form({ kind: String(CORRECTION_KIND.AddRequest), startTime: "09:00", endTime: "12:00" }),
    );
    expect(timed.granularity).toBe(0);
    expect(timed.startPart).toBeUndefined();
  });

  it("时长留空时交给后端按考勤组口径算，填了就按填的走", () => {
    const base = { kind: String(CORRECTION_KIND.AddRequest), startTime: "09:00", endTime: "12:00" };
    expect(
      toCreateCorrectionDto(EMPLOYEE, DATE, form({ ...base, statedDuration: "" })).statedDuration,
    ).toBeUndefined();
    expect(
      toCreateCorrectionDto(EMPLOYEE, DATE, form({ ...base, statedDuration: "1.5", statedUnit: "1" })).statedDuration,
    ).toBe(1.5);
  });

  it("外出恒按时刻且不带假别、出差恒按半天，不受按半天开关影响", () => {
    const outing = toCreateCorrectionDto(
      EMPLOYEE,
      DATE,
      form({
        kind: String(CORRECTION_KIND.AddRequest),
        requestKind: "1",
        granularity: "1",
        startTime: "09:00",
        endTime: "12:00",
        leaveType: "2",
      }),
    );
    expect(outing.granularity).toBe(0);
    // 外出与出差没有假别，带上去就成了一条没人授权的说明
    expect(outing.leaveType).toBeUndefined();

    const trip = toCreateCorrectionDto(
      EMPLOYEE,
      DATE,
      form({ kind: String(CORRECTION_KIND.AddRequest), requestKind: "2", granularity: "0", startTime: "09:00" }),
    );
    expect(trip.granularity).toBe(1);
  });

  it("只有补打卡才带补卡计数的选择", () => {
    expect(toCreateCorrectionDto(EMPLOYEE, DATE, form({ punchTime: "08:00", countAsMakeup: false })).countAsMakeup).toBe(
      false,
    );
    const excuse = toCreateCorrectionDto(
      EMPLOYEE,
      DATE,
      form({ kind: String(CORRECTION_KIND.ExcuseDay), excusedFlags: 1 }),
    );
    expect(excuse.countAsMakeup).toBeUndefined();
  });
});

describe("correctionErrors", () => {
  it("按形式要求各自的必填项、理由至少五个字、区间不得倒置", () => {
    const request = String(CORRECTION_KIND.AddRequest);
    const cases: [string, Partial<CorrectionFormValues>, string[]][] = [
      ["填全后没有错误", { punchTime: "08:30" }, []],
      ["理由不足五个字", { reason: "漏打", punchTime: "08:30" }, ["App::CorrectionReasonTooShort"]],
      ["补打卡要时刻", { kind: String(CORRECTION_KIND.AddPunch) }, ["App::CorrectionPunchTimeRequired"]],
      ["作废要目标卡", { kind: String(CORRECTION_KIND.VoidPunch) }, ["App::CorrectionTargetPunchRequired"]],
      ["豁免要豁免位", { kind: String(CORRECTION_KIND.ExcuseDay) }, ["App::CorrectionExcusedFlagsRequired"]],
      [
        "豁免区间倒置",
        { kind: String(CORRECTION_KIND.ExcuseDay), excusedFlags: 1, dateFrom: "2026-08-05", dateTo: "2026-08-04" },
        ["App::CorrectionDateRangeInvalid"],
      ],
      [
        "补假勤单要假别与起止时刻，且结束不得早于开始",
        { kind: request, dateFrom: "2026-08-05", dateTo: "2026-08-04" },
        ["App::CorrectionLeaveTypeRequired", "App::CorrectionDateRangeInvalid", "App::CorrectionRequestTimeRequired"],
      ],
      [
        "同一天从下午请到上午什么都覆盖不到",
        { kind: request, granularity: "1", leaveType: "2", startPart: "1", endPart: "0" },
        ["App::CorrectionHalfDayRangeInvalid"],
      ],
    ];
    for (const [label, overrides, expected] of cases) {
      expect(correctionErrors(form(overrides)), label).toEqual(expected);
    }
  });
});

describe("rangeDayCount", () => {
  it("含首尾，跨月跨夏令时切换都不差一天；起止缺失或倒置时算不出天数", () => {
    expect(rangeDayCount("2026-08-03", "2026-08-03")).toBe(1);
    expect(rangeDayCount("2026-03-01", "2026-04-01")).toBe(32);
    expect(rangeDayCount("2026-08-05", "2026-08-04")).toBe(0);
    expect(rangeDayCount("", "2026-08-04")).toBe(0);
  });
});

describe("payloadErrors", () => {
  it("不看理由：自动预览要在 HR 写理由之前就能跑", () => {
    const values = form({ kind: String(CORRECTION_KIND.AddPunch), punchTime: "08:30", reason: "" });
    expect(correctionErrors(values)).toContain("App::CorrectionReasonTooShort");
    expect(payloadErrors(values)).toEqual([]);
  });
});

describe("rawIfDiffers", () => {
  it("只在原算与生效不同时显示原算值，没有原算值返回 null，生效值缺失按 0 比", () => {
    const cases: [string, number | undefined, number | undefined, number | null][] = [
      ["原算与生效一致", 30, 30, null],
      ["没有原算值（未纠正的天）", 30, undefined, null],
      ["生效值缺失、原算为零", undefined, 0, null],
      ["生效值缺失、原算非零", undefined, 60, 60],
    ];
    for (const [label, effective, raw, expected] of cases) {
      expect(rawIfDiffers(effective, raw), label).toBe(expected);
    }
  });
});

describe("activeCorrections / isCorrected", () => {
  const day = (corrections: DayDto["corrections"], correctionId?: string): DayDto => ({
    date: DATE,
    corrections,
    correctionId,
  });

  it("作废的纠正不算，生效中的或日判定只回传 correctionId 都算已纠正", () => {
    const voided = day([{ id: "c1", status: 1 }]);
    expect(activeCorrections(voided)).toEqual([]);
    expect(isCorrected(voided)).toBe(false);
    expect(isCorrected(day([{ id: "c1", status: 0 }]))).toBe(true);
    expect(isCorrected(day([], "c1"))).toBe(true);
  });
});

/** 后端测试 `Should_Expose_The_Expected_Window_And_The_Delay_Behind_A_Folded_Verdict` 的那一天：
 *  弹性 08:00–09:00 班，10:30 打卡、19:53 走，迟到判 0、旷工 90。 */
const FLEXIBLE_LATE_SEGMENT: NonNullable<DayDto["segments"]>[number] = {
  index: 0,
  plannedStartLocal: "2026-08-31T08:00:00",
  plannedEndLocal: "2026-08-31T18:30:00",
  expectedStartLocal: "2026-08-31T09:00:00",
  expectedEndLocal: "2026-08-31T18:30:00",
  checkInLocal: "2026-08-31T10:30:00",
  checkOutLocal: "2026-08-31T19:53:00",
  arrivalDelayMinutes: 90,
  departureAdvanceMinutes: 0,
  lateMinutes: 0,
  earlyLeaveMinutes: 0,
  absentMinutes: 90,
  lateFoldedIntoAbsence: true,
  earlyLeaveFoldedIntoAbsence: false,
};

describe("expectedWindowShifts", () => {
  it("与班次区间一致时不说明；收窄时有已通过的申请归给假勤，否则是弹性班顺延", () => {
    const unchanged = {
      ...FLEXIBLE_LATE_SEGMENT,
      expectedStartLocal: FLEXIBLE_LATE_SEGMENT.plannedStartLocal,
      expectedEndLocal: FLEXIBLE_LATE_SEGMENT.plannedEndLocal,
    };
    expect(expectedWindowShifts({ segments: [unchanged] })).toEqual([]);

    const flexible = expectedWindowShifts({ segments: [FLEXIBLE_LATE_SEGMENT] });
    expect(flexible).toHaveLength(1);
    expect(flexible[0].cause).toBe("flexible");
    expect(flexible[0].expectedStartLocal).toBe("2026-08-31T09:00:00");

    const withRequest = (status: number) =>
      expectedWindowShifts({ segments: [FLEXIBLE_LATE_SEGMENT], requestDetails: [{ id: "r1", status: status as never }] })[0].cause;
    expect(withRequest(REQUEST_STATUS_APPROVED)).toBe("request");
    expect(withRequest(3)).toBe("flexible");
  });
});

describe("foldedVerdicts", () => {
  it("迟到或早退被整段折进旷工时逐段给出折算前的分钟数", () => {
    const cases: [string, NonNullable<DayDto["segments"]>, unknown[]][] = [
      ["迟到折进旷工", [FLEXIBLE_LATE_SEGMENT], [{ index: 0, kind: "late", minutes: 90 }]],
      [
        "迟到照常判罚就没有折算可说",
        [{ ...FLEXIBLE_LATE_SEGMENT, lateMinutes: 90, lateFoldedIntoAbsence: false }],
        [],
      ],
      [
        "宽限内的延迟撞上别处来的旷工，不报成折算",
        [{ ...FLEXIBLE_LATE_SEGMENT, arrivalDelayMinutes: 3, absentMinutes: 240, lateFoldedIntoAbsence: false }],
        [],
      ],
      [
        "早退侧对称",
        [
          {
            ...FLEXIBLE_LATE_SEGMENT,
            arrivalDelayMinutes: 0,
            departureAdvanceMinutes: 45,
            lateFoldedIntoAbsence: false,
            earlyLeaveFoldedIntoAbsence: true,
          },
        ],
        [{ index: 0, kind: "earlyLeave", minutes: 45 }],
      ],
      [
        "另一段照常判了迟到，不影响这一段的折算说明",
        [
          FLEXIBLE_LATE_SEGMENT,
          { ...FLEXIBLE_LATE_SEGMENT, index: 1, arrivalDelayMinutes: 12, lateMinutes: 12, absentMinutes: 0, lateFoldedIntoAbsence: false },
        ],
        [{ index: 0, kind: "late", minutes: 90 }],
      ],
    ];
    for (const [label, segments, expected] of cases) {
      expect(foldedVerdicts({ segments }), label).toEqual(expected);
    }
  });
});

describe("noSegmentsReasonKey", () => {
  const KIND = { 0: "App::DayKind:ScheduledWorkday", 1: "App::DayKind:RestDay" };
  const REASON = { 0: "App::CalculatedReason:Calculated", 1: "App::CalculatedReason:NotEnded" };

  it("非工作日说假别，未核算说原因，全勤推定说不看打卡，已核算无段留给调用方兜底", () => {
    expect(noSegmentsReasonKey({ kind: 1, calculated: false } as never, KIND, REASON)).toBe("App::DayKind:RestDay");
    expect(
      noSegmentsReasonKey({ kind: 0, calculated: false, calculatedReason: 1 } as never, KIND, REASON),
    ).toBe("App::CalculatedReason:NotEnded");
    expect(noSegmentsReasonKey({ kind: 0, calculated: true } as never, KIND, REASON)).toBeUndefined();
    const presumed: DayDto = { kind: 0, calculated: true, settlementMode: SETTLEMENT_MODE.PresumedPresent };
    expect(noSegmentsReasonKey(presumed, KIND, REASON)).toBe("App::DayPresumedPresent");
  });
});

describe("hasExpectedWindow", () => {
  it("起止相同或缺字段按零宽处理，有宽度时才是真正的出勤要求", () => {
    expect(
      hasExpectedWindow({ expectedStartLocal: "2026-08-03T18:30:00", expectedEndLocal: "2026-08-03T18:30:00" }),
    ).toBe(false);
    expect(hasExpectedWindow({})).toBe(false);
    expect(
      hasExpectedWindow({ expectedStartLocal: "2026-08-03T09:00:00", expectedEndLocal: "2026-08-03T18:30:00" }),
    ).toBe(true);
  });

  it("整段被假勤盖满的倒挂区间按无出勤要求说明，不写成收窄为 17:30 → 13:10", () => {
    const inverted: DayDto = {
      requestDetails: [{ status: 0 }],
      segments: [
        {
          index: 1,
          plannedStartLocal: "2026-06-11T13:10:00",
          plannedEndLocal: "2026-06-11T17:30:00",
          expectedStartLocal: "2026-06-11T17:30:00",
          expectedEndLocal: "2026-06-11T13:10:00",
        },
      ],
    };
    expect(hasExpectedWindow(inverted.segments![0])).toBe(false);
    expect(expectedWindowShifts(inverted)[0].covered).toBe(true);
  });
});

describe("approvedFirst", () => {
  it("已通过的排在撤回、驳回、待审之前，同组内保持原序", () => {
    const requests = [
      { id: "revoked", status: 1 },
      { id: "rejected", status: 3 },
      { id: "approved-a", status: REQUEST_STATUS_APPROVED },
      { id: "pending", status: 2 },
      { id: "approved-b", status: REQUEST_STATUS_APPROVED },
    ];
    expect(approvedFirst(requests).map((request) => request.id)).toEqual([
      "approved-a",
      "approved-b",
      "revoked",
      "rejected",
      "pending",
    ]);
  });
});
