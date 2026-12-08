import { describe, expect, it } from "vitest";
import { punchSourceKey } from "./punch-source";

describe("punchSourceKey", () => {
	it.each([
		[{ source: 0, isApiSynced: true }, "App::PunchSource:WeComApi"],
		[{ source: 0, isApiSynced: false }, "App::PunchSource:WeCom"],
		[{ source: 1, isApiSynced: false }, "App::PunchSource:Makeup"],
	])("%j 显示为 %s", (punch, expected) => {
		expect(punchSourceKey(punch)).toBe(expected);
	});
});
