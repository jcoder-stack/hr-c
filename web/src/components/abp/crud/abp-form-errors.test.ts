import { describe, expect, it } from "vitest";
import { AbpApiError } from "@/api/mutator";
import { abpErrorMessage } from "@/components/abp/crud/abp-form-errors";

const apiError = (status: number, body: unknown) =>
  new AbpApiError(status, body, "DELETE", "/api/attendance/attendance-groups/1");

describe("abpErrorMessage", () => {
  it("业务拒绝取后端的 message，校验失败取逐条消息且同一消息只出一次", () => {
    const business = apiError(403, { error: { code: "Attendance:X", message: "考勤组仍被 3 条规则引用" } });
    expect(abpErrorMessage(business)).toBe("考勤组仍被 3 条规则引用");
    const validation = apiError(400, {
      error: {
        message: "Your request is not valid!",
        validationErrors: [
          { message: "起止日期不合法", members: ["From", "To"] },
          { message: "名称必填", members: ["Name"] },
        ],
      },
    });
    expect(abpErrorMessage(validation)).toBe("起止日期不合法\n名称必填");
  });

  it("取不到理由时返回 undefined：5xx 通用文案、不是 ABP 错误信封、message 为空，或非 HTTP 异常", () => {
    expect(abpErrorMessage(apiError(500, { error: { message: "服务器内部错误" } }))).toBeUndefined();
    expect(abpErrorMessage(apiError(404, undefined))).toBeUndefined();
    expect(abpErrorMessage(apiError(403, { error: { message: "  " } }))).toBeUndefined();
    // 网络失败的英文原文不给用户看
    expect(abpErrorMessage(new TypeError("Failed to fetch"))).toBeUndefined();
  });
});
