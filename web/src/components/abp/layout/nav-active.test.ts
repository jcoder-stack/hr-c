import { describe, expect, it } from "vitest";
import { activeMenuPath } from "./nav-active";

const MENU = ["/home", "/periods", "/identity", "/identity/users", "/identity/roles"];

describe("activeMenuPath", () => {
  it("命中自身或其下详情页，只在段边界命中，取最长匹配，忽略末尾斜杠", () => {
    const cases: [string, string | undefined][] = [
      ["/periods", "/periods"],
      ["/periods/2026-08/issues", "/periods"],
      ["/periods-archive", undefined],
      ["/profile", undefined],
      ["/identity/users/1", "/identity/users"],
      ["/periods/", "/periods"],
    ];
    for (const [path, expected] of cases) expect(activeMenuPath(MENU, path), path).toBe(expected);
  });
});
