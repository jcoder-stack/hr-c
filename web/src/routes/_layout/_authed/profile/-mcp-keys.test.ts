import { describe, expect, it } from "vitest";
import { expiryDisplayDate, expiryInstant, parseMaxPerUser, rootCertCommands } from "./-mcp-keys";

describe("expiryInstant", () => {
  it("选的日期当天整天可用（租户时区次日 0 点），没选日期即永不过期", () => {
    expect(expiryInstant("2026-10-01", "Asia/Shanghai")).toBe("2026-10-01T16:00:00.000Z");
    expect(expiryInstant("2026-10-01", "America/New_York")).toBe("2026-10-02T04:00:00.000Z");
    expect(expiryInstant("", "Asia/Shanghai")).toBeUndefined();
  });
});

describe("rootCertCommands", () => {
  it("默认端口按主机名给出明文 /setup/ 的两条命令，非默认端口推不出明文端口不给", () => {
    const commands = rootCertCommands("https://10.0.0.10");
    expect(commands?.mac).toContain("http://10.0.0.10/setup/install.sh");
    expect(commands?.windows).toContain("http://10.0.0.10/setup/install.ps1");
    expect(rootCertCommands("https://10.0.0.30:8444")).toBeNull();
  });
});

describe("parseMaxPerUser", () => {
  it("功能值是字符串；空或非数字返回 undefined，由调用方显示为未知而不是 0", () => {
    expect(parseMaxPerUser("5")).toBe(5);
    expect(parseMaxPerUser("0")).toBe(0);
    expect(parseMaxPerUser("")).toBeUndefined();
    expect(parseMaxPerUser("abc")).toBeUndefined();
  });
});

describe("expiryDisplayDate", () => {
  it("是 expiryInstant 的逆运算，落在租户时区当天中间的时刻按当天显示", () => {
    expect(expiryDisplayDate(expiryInstant("2026-09-30", "Asia/Shanghai")!, "Asia/Shanghai")).toBe("2026-09-30");
    expect(expiryDisplayDate("2026-10-01T03:00:00.000Z", "Asia/Shanghai")).toBe("2026-10-01");
  });
});
