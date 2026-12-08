import type { Localize } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import type {
  JcStackAttendancePolicyCreateRuleGroupMappingDto as CreateRuleMappingDto,
  JcStackAttendancePolicyRuleGroupMappingDto as RuleMappingDto,
  JcStackAttendancePolicyUpdateRuleGroupMappingDto as UpdateRuleMappingDto,
} from "@/api/models";
import { postApiAttendanceRuleMappingsBody } from "@/api/schemas/rule-group-mapping/rule-group-mapping";
import { monthBounds, toDateInput, toDateOnly } from "@/components/attendance/time";

/** 未登记规则的查询范围：上月一号到本月末。已封账的月份后端自己会裁掉，这里只需盖住
 *  HR 还可能在处理的两个月。 */
export function unregisteredRange(today: string): { from: string; to: string } {
  const year = Number(today.slice(0, 4));
  const month0 = Number(today.slice(5, 7)) - 1;
  // month0 - 1 为 -1 时 Date.UTC 自己退到上一年 12 月
  return { from: monthBounds(year, month0 - 1)[0], to: monthBounds(year, month0)[1] };
}

/** 与后端同一口径：登记的名称自己带括号（半角或全角）时只对得上一模一样的全名；
 *  否则企微规则名去掉括号及其内容后相同就算对上。 */
export function matchesFullNameOnly(name: string | null | undefined): boolean {
  return /[()（）]/.test(name ?? "");
}

const collator = new Intl.Collator("zh-Hans", { numeric: true });

const SORT_VALUE: Record<string, (row: RuleMappingDto) => string> = {
  name: (row) => row.name ?? "",
  attendanceGroupName: (row) => row.attendanceGroupName ?? "",
  effectiveFrom: (row) => row.effectiveFrom ?? "",
  // 一直有效的排在所有有截止日的之后
  effectiveTo: (row) => row.effectiveTo ?? "9999-12-31",
};

/**
 * 列表端点一次返回全量、不分页。表格按服务端分页渲染，原样交上去页码会按总数算出好几页、
 * 行却一行不切；所以搜索、排序、切页都在这里做完，交回去的才是「一页」。
 */
export function pageMappings(
  items: RuleMappingDto[],
  params: { Filter?: string; Sorting?: string; SkipCount?: number; MaxResultCount?: number },
): { items: RuleMappingDto[]; totalCount: number } {
  const keyword = params.Filter?.trim().toLowerCase() ?? "";
  let rows = keyword ? items.filter((row) => (row.name ?? "").toLowerCase().includes(keyword)) : items;

  const [sortField, direction] = (params.Sorting ?? "").split(",")[0].trim().split(/\s+/);
  const sortValue = SORT_VALUE[sortField];
  if (sortValue) {
    const sign = direction === "desc" ? -1 : 1;
    rows = [...rows].sort((a, b) => sign * collator.compare(sortValue(a), sortValue(b)));
  }

  const skip = params.SkipCount ?? 0;
  const take = params.MaxResultCount ?? rows.length;
  return { items: rows.slice(skip, skip + take), totalCount: rows.length };
}

/** 「忽略」在下拉里要占一个真实选项值：空串留给「还没选」，否则漏选会被悄悄存成忽略。 */
export const IGNORE_TARGET = "ignore";

export interface RuleMappingFormValues {
  name: string;
  /** 考勤组 id、`IGNORE_TARGET`，或空串表示还没选。 */
  target: string;
  effectiveFrom: string;
  effectiveTo: string;
}

export const EMPTY_VALUES: RuleMappingFormValues = {
  name: "",
  target: "",
  effectiveFrom: "",
  effectiveTo: "",
};

/** 从「未登记的规则」点进来时传入的是只带名称与起始日的半成品（没有 id）；
 *  这时对应到哪里还没定，target 留空让 HR 自己选。 */
export function toValues(record: RuleMappingDto): RuleMappingFormValues {
  return {
    name: record.name ?? "",
    target: record.id === undefined ? "" : (record.attendanceGroupId ?? IGNORE_TARGET),
    effectiveFrom: toDateInput(record.effectiveFrom),
    effectiveTo: toDateInput(record.effectiveTo),
  };
}

const targetGroupId = (target: string) => (target === IGNORE_TARGET ? null : target);

export function toUpdateInput(v: RuleMappingFormValues): UpdateRuleMappingDto {
  return {
    attendanceGroupId: targetGroupId(v.target),
    effectiveFrom: v.effectiveFrom,
    effectiveTo: toDateOnly(v.effectiveTo) ?? null,
  };
}

export function toCreateInput(v: RuleMappingFormValues): CreateRuleMappingDto {
  return { ...toUpdateInput(v), name: v.name.trim() };
}

/** 以 POST body schema 为基底保留名称长度上限。考勤组 id 是 ABP 顺序 GUID，过不了生成 schema 的
 *  `zod.uuid()`；日期字段表单里恒为字符串、未填是空串，一并收成纯字符串。编辑态名称不可改但仍在
 *  表单值里，同一份 schema 两态通用。 */
export function createRuleMappingSchema(L: Localize) {
  return postApiAttendanceRuleMappingsBody
    .omit({ attendanceGroupId: true })
    .extend({
      name: postApiAttendanceRuleMappingsBody.shape.name.refine((value) => value.trim() !== "", L("Form:Required")),
      target: z.string().min(1, L("Form:Required")),
      effectiveFrom: z.string().min(1, L("Form:Required")),
      effectiveTo: z.string(),
    })
    .superRefine((value, ctx) => {
      if (value.effectiveTo !== "" && value.effectiveTo < value.effectiveFrom) {
        ctx.addIssue({
          code: "custom",
          path: ["effectiveTo"],
          message: L("App::RuleMappingToBeforeFrom"),
        });
      }
    });
}
