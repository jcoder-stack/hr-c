import { describe, expect, it } from "vitest";
import { exportUrl } from "./download";

describe("exportUrl", () => {
  it("多部门、多考勤组用重复键，「仅本部门」显式发 false，不限考勤组时不发这个键", () => {
    const multi = exportUrl("period", "2026-08", {
      format: "xlsx",
      departmentIds: ["a1", "b2"],
      includeSubDepartments: true,
      attendanceGroupIds: ["g1", "g2"],
    });
    // 方括号形式后端绑不上
    expect(multi).not.toContain("%5B");
    const params = new URLSearchParams(multi.split("?")[1]);
    expect(params.getAll("departmentIds")).toEqual(["a1", "b2"]);
    expect(params.getAll("attendanceGroupIds")).toEqual(["g1", "g2"]);

    // 缺省键会被后端当成默认的含子部门
    const own = new URLSearchParams(
      exportUrl("period", "2026-08", { format: "csv", includeSubDepartments: false }).split("?")[1],
    );
    expect(own.get("includeSubDepartments")).toBe("false");
    expect(own.has("attendanceGroupIds")).toBe(false);
    expect(own.get("format")).toBe("csv");
  });
});
