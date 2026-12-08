import { environmentManager, QueryClient } from "@tanstack/react-query";
import { afterAll, beforeAll, describe, expect, it } from "vitest";
import { recalculationLanded, waitForQuery } from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";

const OLD = "2026-11-04T01:00:00Z";
const NEW = "2026-11-04T01:00:09Z";

describe("recalculationLanded", () => {
  it.each([
    ["范围内的日子换了核算时间", [{ date: "2026-10-05", calculatedAtUtc: OLD }], [{ date: "2026-10-05", calculatedAtUtc: NEW }], true],
    ["原本未核算的一天算出了结果", [{ date: "2026-10-05" }], [{ date: "2026-10-05", calculatedAtUtc: NEW }], true],
    ["重算增删了日行", [{ date: "2026-10-05", calculatedAtUtc: OLD }], [], true],
    ["核算时间没变", [{ date: "2026-10-05", calculatedAtUtc: OLD }], [{ date: "2026-10-05", calculatedAtUtc: OLD }], false],
    ["只有范围外的日子变了", [{ date: "2026-10-09", calculatedAtUtc: OLD }], [{ date: "2026-10-09", calculatedAtUtc: NEW }], false],
  ])("%s", (_, before, after, landed) => {
    expect(recalculationLanded(before, after, "2026-10-05", "2026-10-06")).toBe(landed);
  });
});

describe("waitForQuery", () => {
  // QueryObserver 在没有 window 的环境里不启动定时重取
  beforeAll(() => environmentManager.setIsServer(() => false));
  afterAll(() => environmentManager.setIsServer(() => typeof window === "undefined"));

  const timing = { intervalMs: 5, timeoutMs: 200 };
  const options = (queryFn: () => Promise<number>) => ({ queryKey: ["stamp"], queryFn, retry: false });

  it("一次取数失败后继续等，等到就停，结果写回缓存", async () => {
    const client = new QueryClient();
    let calls = 0;
    const queryFn = async () => {
      calls++;
      if (calls === 1) throw new Error("network");
      return calls;
    };
    await expect(waitForQuery(client, options(queryFn), (stamp) => stamp === 3, timing)).resolves.toBe(true);
    expect(client.getQueryData(["stamp"])).toBe(3);
    const stopped = calls;
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(calls).toBe(stopped);
  });

  it("超时还没等到就放弃，并停止重取", async () => {
    const client = new QueryClient();
    let calls = 0;
    const queryFn = async () => ++calls;
    await expect(waitForQuery(client, options(queryFn), () => false, { intervalMs: 5, timeoutMs: 40 })).resolves.toBe(false);
    expect(calls).toBeGreaterThan(1);
    const stopped = calls;
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(calls).toBe(stopped);
  });

  it("缓存里已经是目标数据时不用等下一轮", async () => {
    const client = new QueryClient();
    client.setQueryData(["stamp"], 9);
    const queryFn = async () => 9;
    await expect(waitForQuery(client, options(queryFn), (stamp) => stamp === 9, timing)).resolves.toBe(true);
  });
});
