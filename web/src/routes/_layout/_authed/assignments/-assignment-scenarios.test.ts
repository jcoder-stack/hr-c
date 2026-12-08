import { describe, expect, it } from "vitest";
import { ASSIGNMENT_SCENARIO, scenarioQueryParams } from "./-assignment-scenarios";

const base = { scenario: "", departmentId: "", expiringWithinDays: "" };

describe("scenarioQueryParams", () => {
  it("没选场景，或「N 天内到期」缺天数、填 0 或非正整数时不发请求", () => {
    expect(scenarioQueryParams(base).ready).toBe(false);
    for (const days of ["", "0", "七", "-3", "3.5"]) {
      expect(scenarioQueryParams({ ...base, scenario: "3", expiringWithinDays: days }).ready, days).toBe(false);
    }
  });

  it("选了就能查；部门与天数只在有值且场景需要时下发", () => {
    const query = scenarioQueryParams({ ...base, scenario: "1" });
    expect(query.ready).toBe(true);
    expect(query.params).toEqual({ Scenario: ASSIGNMENT_SCENARIO.ExcludedWithoutManual });

    const expiring = scenarioQueryParams({ ...base, scenario: "3", expiringWithinDays: "30" });
    expect(expiring.ready).toBe(true);
    expect(expiring.params).toEqual({ Scenario: ASSIGNMENT_SCENARIO.ExpiringSoon, ExpiringWithinDays: 30 });

    // 换回不需要天数的场景时不带上残留的天数
    expect(scenarioQueryParams({ ...base, scenario: "2", expiringWithinDays: "30" }).params.ExpiringWithinDays).toBeUndefined();
  });
});
