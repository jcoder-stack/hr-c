import { describe, expect, it } from "vitest";
import { abpErrorText, exportErrorFallbackKey, exportErrorPage, wantsHtml } from "@/components/attendance/export-error-page";

describe("wantsHtml", () => {
  it.each([
    ["text/html,application/xhtml+xml,*/*;q=0.8", true],
    ["application/json", false],
    ["*/*", false],
    [null, false],
  ])("%s → %s", (accept, expected) => {
    expect(wantsHtml(accept)).toBe(expected);
  });
});

describe("abpErrorText", () => {
  it.each([
    ['{"error":{"message":"周期不存在","details":"2026-13"}}', "周期不存在\n2026-13"],
    ['{"error":{"message":"周期不存在","details":null}}', "周期不存在"],
    ['{"error":{"message":"  "}}', null],
    ["Forbidden", null],
    ["", null],
  ])("%s", (body, expected) => {
    expect(abpErrorText(body)).toBe(expected);
  });
});

describe("exportErrorFallbackKey", () => {
  it.each([
    [401, "ExportError:Unauthenticated"],
    [403, "ExportError:Forbidden"],
    [500, "ExportError:Generic"],
    [502, "ExportError:Generic"],
  ])("%i", (status, key) => {
    expect(exportErrorFallbackKey(status)).toBe(key);
  });
});

describe("exportErrorPage", () => {
  it("后端正文里的标签被转义，不会当成页面执行", () => {
    const page = exportErrorPage(400, '{"error":{"message":"<script>x</script>"}}', "zh-CN");
    expect(page).not.toContain("<script>x");
    expect(page).toContain("&lt;script&gt;");
  });
});
