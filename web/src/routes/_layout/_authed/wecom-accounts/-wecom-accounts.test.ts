import { describe, expect, it } from "vitest";
import { availableActions, UNBOUND_STATUS } from "./-wecom-accounts";

describe("availableActions", () => {
  it("pending allows bind and ignore, ignored only bind, bound nothing", () => {
    expect(availableActions(UNBOUND_STATUS.Pending, true)).toEqual({ bind: true, ignore: true });
    expect(availableActions(UNBOUND_STATUS.Ignored, true)).toEqual({ bind: true, ignore: false });
    expect(availableActions(UNBOUND_STATUS.Bound, true)).toEqual({ bind: false, ignore: false });
  });

  it("allows nothing without permission, regardless of status", () => {
    expect(availableActions(UNBOUND_STATUS.Pending, false)).toEqual({ bind: false, ignore: false });
  });
});
