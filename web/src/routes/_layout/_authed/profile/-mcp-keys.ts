import { addDays, todayIso, zonedMidnightUtc } from "@/components/attendance/time";

/** 与后端 McpKeyStatus 枚举同值；状态由服务端按它的时钟算好，前端不自己比时间。 */
export const MCP_KEY_STATUS = { Usable: 0, Expired: 1, Revoked: 2 } as const;

export const MAX_PER_USER_FEATURE = "Attendance.McpKeys.MaxPerUser";

/** 用户选的是「用到哪天为止」：次日租户时区 0 点的时刻，当天整天可用。空串 = 永不过期。 */
export function expiryInstant(date: string, timeZone: string): string | undefined {
  if (!date) return undefined;
  return new Date(zonedMidnightUtc(addDays(date, 1), timeZone)).toISOString();
}

/** expiryInstant 的逆运算：过期时刻前 1 毫秒在租户时区的日期，即最后可用的那一天。 */
export function expiryDisplayDate(expiresAt: string, timeZone: string): string {
  return todayIso(timeZone, new Date(Date.parse(expiresAt) - 1));
}

export function mcpUrl(origin: string): string {
  return `${origin.replace(/\/+$/, "")}/mcp`;
}

/**
 * 装根证书的一行命令：网关以明文 http 提供 /setup/（装证书前 https 还不受信）。
 * 站点用了非默认端口时推不出明文端口，返回 null，界面退回文字说明。
 */
export function rootCertCommands(origin: string): { mac: string; windows: string } | null {
  const url = new URL(origin);
  if (url.port) return null;
  return {
    mac: `curl -fsSL http://${url.hostname}/setup/install.sh | bash`,
    windows: `irm http://${url.hostname}/setup/install.ps1 | iex`,
  };
}

/** 技能包由 MCP 服务公开提供，下载不需要登录；同源相对路径，SSR 与浏览器一致。 */
export const SKILL_DOWNLOAD_PATH = "/mcp/skills/hr-c-assistant.zip";

/** WorkBuddy 等按 mcpServers JSON 配置的客户端直接粘贴。 */
export function clientConfigJson(url: string, key: string): string {
  return JSON.stringify(
    { mcpServers: { hrc: { type: "streamableHttp", url, headers: { Authorization: `Bearer ${key}` } } } },
    null,
    2,
  );
}

export function claudeCommand(url: string, key: string): string {
  return `claude mcp add --transport http hrc ${url} --header "Authorization: Bearer ${key}"`;
}

export function usableCount(items: { status?: number }[]): number {
  return items.filter((item) => item.status === MCP_KEY_STATUS.Usable).length;
}

export function canRevoke(key: { status?: number }): boolean {
  return key.status !== MCP_KEY_STATUS.Revoked;
}

/** 还能用的密钥要先撤销才能删；已撤销或已过期的才能删。 */
export function canDelete(key: { status?: number }): boolean {
  return key.status !== MCP_KEY_STATUS.Usable;
}

/** feature-management 的值一律是字符串。 */
export function parseMaxPerUser(value: string | null | undefined): number | undefined {
  if (value == null || value.trim() === "") return undefined;
  const n = Number(value);
  return Number.isInteger(n) ? n : undefined;
}
