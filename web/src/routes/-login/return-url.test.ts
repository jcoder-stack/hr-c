import { describe, expect, it } from "vitest";
import { resolveReturnUrl } from "./return-url";

describe("resolveReturnUrl", () => {
  it("accepts a same-origin relative path, rejects cross-origin URLs, falls back to home when missing", () => {
    expect(resolveReturnUrl("/periods/2026-08/setup-issues")).toBe("/periods/2026-08/setup-issues");
    expect(resolveReturnUrl("//evil.com")).toBe("/");
    expect(resolveReturnUrl("https://evil.com")).toBe("/");
    expect(resolveReturnUrl(undefined)).toBe("/");
  });
});
