import { describe, expect, it } from "vitest";
import { tenantTimeZone } from "@/components/attendance/tenant-time-zone";

const config = (timing: unknown) => ({ timing }) as never;

describe("tenantTimeZone", () => {
  it("取 application-configuration 归一后的 IANA 名；未配置、无法识别（iana 为 null）或 timing 整个缺失时按 UTC，与后端回落一致", () => {
    expect(tenantTimeZone(config({ timeZone: { iana: { timeZoneName: "Asia/Shanghai" }, windows: { timeZoneId: "China Standard Time" } } }))).toBe("Asia/Shanghai");
    expect(tenantTimeZone(config({ timeZone: { iana: { timeZoneName: null }, windows: { timeZoneId: null } } }))).toBe("UTC");
    expect(tenantTimeZone(config({ timeZone: { iana: { timeZoneName: "" } } }))).toBe("UTC");
    expect(tenantTimeZone({} as never)).toBe("UTC");
  });
});
