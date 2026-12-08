/** 查询表单的起止日期收窄到周期之内：留空或越出周期的一端按周期边界，不让清单查到别的周期。
 *  周期区间未知时两端都给 undefined，查询照旧挂起。 */
export function clampIssueRange(
  periodFrom: string | undefined,
  periodTo: string | undefined,
  params: Record<string, unknown>,
): { from: string | undefined; to: string | undefined } {
  if (!periodFrom || !periodTo) return { from: undefined, to: undefined };
  const pick = (value: unknown) => (typeof value === "string" && value !== "" ? value : undefined);
  const from = pick(params.From);
  const to = pick(params.To);
  return {
    from: from && from > periodFrom ? from : periodFrom,
    to: to && to < periodTo ? to : periodTo,
  };
}
