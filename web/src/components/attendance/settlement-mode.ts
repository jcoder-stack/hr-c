/** SettlementMode 后端整型值：0 系统核算、1 人工核算、2 全勤推定。组表单与月报共用这一份，不各抄一遍数字。 */
export const SETTLEMENT_MODE = { System: 0, Manual: 1, PresumedPresent: 2 } as const;

export const SETTLEMENT_MODE_KEYS: Record<number, string> = {
  [SETTLEMENT_MODE.System]: "App::SettlementMode:System",
  [SETTLEMENT_MODE.PresumedPresent]: "App::SettlementMode:PresumedPresent",
  [SETTLEMENT_MODE.Manual]: "App::SettlementMode:Manual",
};

/** 人工核算的人没有日结果，月报数字是零但不能当零看；界面据此留空并标徽标。 */
export function isManualSettlement(mode: number | null | undefined): boolean {
  return mode === SETTLEMENT_MODE.Manual;
}

/** 全勤推定的数字是真的（假勤照记），只是工作日不看打卡；界面标徽标但不留空。 */
export function isPresumedPresent(mode: number | null | undefined): boolean {
  return mode === SETTLEMENT_MODE.PresumedPresent;
}
