import type { ApplicationConfiguration } from "@jcoder-stack/abp-react/core";
import { useAppConfig } from "@jcoder-stack/abp-react/react";
import { formatInstant } from "@/components/attendance/time";
import { cn } from "@/lib/utils";

/** abp-react 的 schema 顶层透传 `timing` 但没给类型，这里只声明要读的那一段。 */
interface TimingConfig {
  timing?: { timeZone?: { iana?: { timeZoneName?: string | null } | null } | null } | null;
}

/** 租户时区的唯一读取点：ABP 设置 `Abp.Timing.TimeZone` 经 application-configuration 归一成 IANA 名。
 *  未配置或无法识别时为空，按 UTC——后端 `SettingTenantTimeZoneProvider` 同样回落 UTC。 */
export function tenantTimeZone(config: ApplicationConfiguration): string {
  return (config as ApplicationConfiguration & TimingConfig).timing?.timeZone?.iana?.timeZoneName || "UTC";
}

export function useTenantTimeZone(): string {
  return tenantTimeZone(useAppConfig());
}

/** 给模块级列定义用：cell 里不能直接调 hook，列定义又必须保持模块级常量。 */
export function Instant(props: { value: string | null | undefined; className?: string; empty?: string }) {
  const timeZone = useTenantTimeZone();
  return (
    <span className={cn("tabular-nums", props.className)}>
      {formatInstant(props.value, timeZone) || props.empty}
    </span>
  );
}
