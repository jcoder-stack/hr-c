import { AbpApiError } from "@/api/mutator";
import {
  type FieldErrors,
  type ServerErrorMap,
  serverSubmitValidator,
} from "@/components/form/server-errors";

interface AbpValidationErrorLike {
  message?: string | null;
  members?: string[] | null;
}

/** ABP 后端 member 名是 PascalCase(如 "Name"、"Details.Email"),前端表单字段是 camelCase;逐段转。 */
function memberToFieldName(member: string): string {
  return member
    .split(".")
    .map((segment) => segment.charAt(0).toLowerCase() + segment.slice(1))
    .join(".");
}

/** 解包 AbpApiError.body.error → validationErrors 展开为通用 FieldErrors。 */
export function abpErrorToFieldErrors(error: unknown): FieldErrors {
  const source = (error instanceof AbpApiError ? error.body?.error : error) as {
    validationErrors?: AbpValidationErrorLike[] | null;
    message?: string;
  } | null;
  const validation = source?.validationErrors;
  if (!Array.isArray(validation) || validation.length === 0) {
    return source?.message ? [{ message: source.message }] : [];
  }
  const out: FieldErrors = [];
  for (const item of validation) {
    if (!item.message) continue;
    if (Array.isArray(item.members) && item.members.length > 0) {
      for (const member of item.members) {
        out.push({ field: memberToFieldName(member), message: item.message });
      }
    } else {
      out.push({ message: item.message });
    }
  }
  return out;
}

/**
 * 取出后端拒绝一个动作时给用户看的理由；取不到可读理由时返回 `undefined`，由调用方退回通用失败文案。
 *
 * 只认 `AbpApiError`：网络失败等非 HTTP 异常的 `message` 是浏览器英文原文，不是给 HR 看的。
 * 5xx 一律不认：ABP 对未处理异常只回「服务器内部错误」的通用文案，业务拒绝走的是 4xx
 * （`BusinessException` 403、校验 400、找不到 404），真有理由不会落在 5xx 上。
 */
export function abpErrorMessage(error: unknown): string | undefined {
  if (!(error instanceof AbpApiError) || error.status >= 500) return undefined;
  // 一条校验消息挂多个 member 时会被展开成多条，这里按文本去重
  const messages = [
    ...new Set(
      abpErrorToFieldErrors(error)
        .map((item) => item.message.trim())
        .filter((message) => message !== ""),
    ),
  ];
  return messages.length > 0 ? messages.join("\n") : undefined;
}

/**
 * 提交被用户主动取消（如保存前的影响预览里点了「取消」）。
 *
 * 取消不是失败：抛它让提交止步，抽屉不关、已填的值不丢，界面上也不出现任何报错。
 */
export class SubmitCancelledError extends Error {
  constructor() {
    super("submit cancelled");
    this.name = "SubmitCancelledError";
  }
}

/** 取消态的「校验未通过」标记。form 位故意不是字符串：`FormErrors` 只渲染字符串错误，
 *  于是表单保持未通过（抽屉不关）却什么都不显示。下次提交时由 useAppForm 清掉这个槽位。 */
const SUBMIT_CANCELLED = { form: { cancelled: true }, fields: {} } as unknown as ServerErrorMap;

/** ABP 版 onSubmitAsync 校验器:serverSubmitValidator 预注入 ABP 错误映射。页面提交一律用它包 mutation。 */
export function abpSubmitValidator<TValue>(
  submit: (value: TValue) => Promise<void>,
): (arg: { value: TValue }) => Promise<ServerErrorMap | null> {
  return async (arg) => {
    let cancelled = false;
    const guarded = async (value: TValue) => {
      try {
        await submit(value);
      } catch (error) {
        cancelled = error instanceof SubmitCancelledError;
        throw error;
      }
    };
    const result = await serverSubmitValidator(guarded, abpErrorToFieldErrors)(arg);
    return cancelled ? SUBMIT_CANCELLED : result;
  };
}
