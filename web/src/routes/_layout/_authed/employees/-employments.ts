export interface SpanLike {
  hireDate?: string | null;
  leaveDate?: string | null;
}

/** 日期取前 10 位：生成的客户端把 DateOnly 当字符串，后端偶尔带时间部分。 */
const day = (value: string | null | undefined) => (value ? value.slice(0, 10) : null);

export function formatSpan(span: SpanLike, ongoing: string): string {
  return `${day(span.hireDate) ?? "—"} ～ ${day(span.leaveDate) ?? ongoing}`;
}

/** 周期页只有一段与本周期相交时，入离职日期取那一段；后端没给段才退回当前一段。 */
export function periodEmploymentDates(employment: {
  hireDate?: string | null;
  leaveDate?: string | null;
  spans?: readonly SpanLike[] | null;
}): { hireDate?: string | null; leaveDate?: string | null } {
  if (employment.spans?.length === 1) {
    const [only] = employment.spans;
    return { hireDate: only.hireDate, leaveDate: only.leaveDate };
  }
  return { hireDate: employment.hireDate, leaveDate: employment.leaveDate };
}

/** 只有一段时不提示：绝大多数人只有一段，提示「共 1 段」只会让 HR 以为有什么要看。 */
export function spanCountBadge(spans: readonly SpanLike[] | null | undefined): number | null {
  return spans && spans.length > 1 ? spans.length : null;
}
