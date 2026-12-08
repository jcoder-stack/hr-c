const PUNCH_SOURCE_KEYS: Record<number, string> = {
	0: "App::PunchSource:WeCom",
	1: "App::PunchSource:Makeup",
	2: "App::PunchSource:Manual",
};

/** 同为企微来源，接口同步的卡会跟着同步增删改，文件导入的不会，HR 要能分清。 */
export function punchSourceKey(punch: {
	source?: number;
	isApiSynced?: boolean;
}): string | undefined {
	if (punch.source === undefined) return undefined;
	return punch.source === 0 && punch.isApiSynced
		? "App::PunchSource:WeComApi"
		: PUNCH_SOURCE_KEYS[punch.source];
}
