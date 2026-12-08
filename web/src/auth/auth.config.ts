import { createAbpAuthRuntime, createAbpProxy } from "@jcoder-stack/abp-react/proxy";

/**
 * auth 策略声明。本目录你唯一需要改的文件。
 * 默认即现行为；每个覆盖项都有默认值，取消注释即生效。
 */
// 浏览器会静默丢弃 http 页面下发的 Secure cookie（localhost 例外），内网以 http 部署时登录后会话存不下来。
// 按对外回调地址的协议决定，换成 https 部署后自动带上 Secure。
export const cookieSecure = !process.env.AUTH_REDIRECT_URI?.startsWith("http://");

const PROXY_TIMEOUT_MS = 180_000;
/** 批量导入一次最多 60 MB，加上 multipart 开销；与 nginx 的 client_max_body_size 64m 对齐。 */
const PROXY_MAX_BODY_BYTES = 64 * 1024 * 1024;

export const createRuntime = () => {
  const runtime = createAbpAuthRuntime(process.env, {
    // HR 在本应用的登录页填账号密码，不跳转到 ABP 登录页。密码授权不走浏览器重定向，
    // 后端 OpenIddict 客户端因此不需要注册回调地址；接入企微或 Keycloak 时删掉这一行。
    strategies: { oidc: false },
    // 企微打卡月度导出两万多行，实跑要几十秒；网关默认 30 秒单次超时会先于后端完成而中断请求。
    // 非幂等的 POST 不重试，所以放宽单次超时不会放大重复提交。
    proxy: { timeoutMs: PROXY_TIMEOUT_MS },
    cookies: { session: { secure: cookieSecure }, login: { secure: cookieSecure } },
  });
  // 运行时选项不暴露 maxBodyBytes，网关默认只放行 10 MB，批量导入的上传会在调用侧被拦下；
  // 只能用同样参数另建一个网关换掉业务请求用的那个（会话刷新用的内部网关不受影响）。
  return {
    ...runtime,
    proxy: createAbpProxy({
      baseUrl: runtime.env.abpBaseUrl,
      timeoutMs: PROXY_TIMEOUT_MS,
      maxBodyBytes: PROXY_MAX_BODY_BYTES,
      logger: runtime.logger,
    }),
  };
};
