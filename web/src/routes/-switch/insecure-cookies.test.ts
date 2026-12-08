import { describe, expect, it } from "vitest";
import { withoutSecureCookies } from "./insecure-cookies";

describe("withoutSecureCookies", () => {
  it("strips Secure from every Set-Cookie and keeps the rest of the response", () => {
    const headers = new Headers({ Location: "/home" });
    headers.append("Set-Cookie", ".AspNetCore.Culture=c%3Den; Path=/; Secure; SameSite=Lax; Max-Age=31536000");
    headers.append("Set-Cookie", "__tenant=; Path=/; Secure; SameSite=Lax; Max-Age=0");
    headers.append("Set-Cookie", "last=1; Path=/; Secure");

    const result = withoutSecureCookies(new Response(null, { status: 302, headers }));

    expect(result.status).toBe(302);
    expect(result.headers.get("Location")).toBe("/home");
    expect(result.headers.getSetCookie()).toEqual([
      ".AspNetCore.Culture=c%3Den; Path=/; SameSite=Lax; Max-Age=31536000",
      "__tenant=; Path=/; SameSite=Lax; Max-Age=0",
      "last=1; Path=/",
    ]);
  });
});
