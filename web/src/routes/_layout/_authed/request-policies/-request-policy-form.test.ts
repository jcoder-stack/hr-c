import { describe, expect, it } from "vitest";
import { createRequestPolicySchema } from "./-request-policy-form";

const L = ((key: string) => key) as never;

const baseValues = {
  kind: "0",
  leaveType: "2",
  durationBasis: "0",
  minimumMinutes: 0,
  roundingMinutes: 0,
  roundingMode: "0",
  deductLunch: false,
  unit: "0",
  countOutsideShift: false,
  minimumHalfDays: "0",
};

describe("createRequestPolicySchema", () => {
  it("请假必须带假别，外出与出差不要求；不起步、不取整、不扣午休即可保存", () => {
    const schema = createRequestPolicySchema(L);
    const leave = schema.safeParse({ ...baseValues, leaveType: "" });
    expect(leave.error?.issues.map((i) => i.path.join("."))).toEqual(["leaveType"]);
    expect(schema.safeParse({ ...baseValues, kind: "1", leaveType: "" }).success).toBe(true);
    expect(schema.safeParse(baseValues).success).toBe(true);
  });
});
