/** 四个申请页签共用的筛选值：员工可空，起止日期必填。 */
export interface RequestQueryValues {
  EmployeeId: string;
  From: string;
  To: string;
}

/** 已提交参数里被 pruneEmpty 剔掉的键（不选人时的 EmployeeId）要还原成空串，
 *  否则下一个页签挂载时表单会拿到 undefined，受控输入会报警。 */
export function pickRequestQuery(
  params: Record<string, unknown>,
  fallback: RequestQueryValues,
): RequestQueryValues {
  return {
    EmployeeId: typeof params.EmployeeId === "string" ? params.EmployeeId : "",
    From: typeof params.From === "string" && params.From !== "" ? params.From : fallback.From,
    To: typeof params.To === "string" && params.To !== "" ? params.To : fallback.To,
  };
}
