import { describe, expect, it } from "vitest";
import { countPendingEmployees } from "./-pending-requests";

const list = (employeeIds: string[], totalCount = employeeIds.length) => ({
  items: employeeIds.map((employeeId) => ({ employeeId })),
  totalCount,
});

describe("countPendingEmployees", () => {
  it.each([
    ["同一人跨类型、同类型多张单只算一人", [list(["a", "a"]), list(["a", "b"]), list([]), list(["c"])], 3, true],
    ["某一类超出能取的条数时数不全", [list(["a"], 1001), list(["b"])], 2, false],
    ["四类都没有", [list([]), list([]), list([]), list([])], 0, true],
  ])("%s", (_, lists, count, complete) => {
    expect(countPendingEmployees(lists)).toEqual({ count, complete });
  });
});
