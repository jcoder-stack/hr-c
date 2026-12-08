import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import { z } from "zod";
import { BrandMark } from "@/components/abp/layout/brand-mark";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { BRAND_TAGLINE } from "@/brand";
import { clientEnv } from "@/env";
import { LoginForm } from "@/routes/-login/login-form";

export const Route = createFileRoute("/login")({
  validateSearch: z.object({
    error: z.string().optional(),
    returnUrl: z.string().optional(),
  }),
  // 年份在 loader 里算：渲染期调 `new Date()` 会让服务端与客户端在跨年那一刻算出不同的年，
  // 水合时翻转。与 `todayIso()` 那几处同一个道理。
  loader: () => ({ year: new Date().getFullYear() }),
  component: LoginPage,
});

/** 主标题。与浏览器标题的后半段同一句，同样不走 i18n —— 它是品牌，不随界面语言改（FE-D35）。 */

/**
 * 登录页。本系统唯一不在后台外壳里的页面，排版刻度也只有这里放宽：主标题 30px，
 * 而后台页标题封顶 24px。
 *
 * 左对齐而不是居中：居中堆叠是模板感的主要来源，而副标题那句有四五十个字符，左对齐才有正常的
 * 阅读测度。品牌块、卡片、页脚共用同一条左边界，读成一栏，不是几个各自居中的块。
 *
 * 字标 20px、标识 36px、主标题 28px。字标一度只有 16px，紧挨着标识时被压得看不出是个锁定——
 * 它和主标题之间差了将近一倍，中间是空的。
 *
 * 刻意不做的四样：第三方登录（`auth.config.ts` 关掉了 oidc，点了只会报错）、注册入口
 * （账号由管理员派发）、Help / Privacy / Terms 页脚（这三个页面不存在，放了就是死链）、
 * 「免费试用」类营销话术（这是内部系统）。
 */
function LoginPage() {
  const L = useLocalization();
  const { error, returnUrl } = Route.useSearch();
  const { year } = Route.useLoaderData();
  return (
    <div className="flex min-h-svh flex-col items-center justify-center bg-muted p-6 md:p-10">
      <div className="flex w-full max-w-[26rem] flex-col gap-7">
        <div className="flex flex-col gap-3">
          <div className="flex items-center gap-2.5">
            <BrandMark className="size-9" />
            <span className="text-xl font-semibold tracking-tight">
              {clientEnv.VITE_APP_TITLE}
            </span>
          </div>
          <div className="flex flex-col gap-2">
            <h1 className="text-[1.75rem] leading-tight font-semibold tracking-tight text-balance">
              {BRAND_TAGLINE}
            </h1>
            <p className="text-sm text-muted-foreground">{L("App::Login:Subheadline")}</p>
          </div>
        </div>
        <Card>
          <CardHeader>
            <CardTitle className="text-lg">{L("App::Login:WelcomeTitle")}</CardTitle>
            <CardDescription>{L("App::Login:WelcomeHint")}</CardDescription>
          </CardHeader>
          <CardContent>
            <LoginForm initialError={error} returnUrl={returnUrl} />
          </CardContent>
        </Card>
        {/* 只签名，不复述。主标题已经把 tagline 说过一遍，页脚再说一遍会把一屏里的品牌名推到
            三次、tagline 推到两次。`mt-2` 让它比栏内其余间距多 8px —— 等距会让它读成和卡片
            同等重要的第三块，而它是个 coda。 */}
        <p className="mt-2 text-xs text-muted-foreground">© {year} {clientEnv.VITE_APP_TITLE}</p>
      </div>
    </div>
  );
}
