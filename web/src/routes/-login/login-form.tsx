import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Eye, EyeOff } from "lucide-react";
import { type FormEvent, useState } from "react";
import { loginWithPasswordFn } from "@/auth/server-fns";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import {
  InputGroup,
  InputGroupAddon,
  InputGroupButton,
  InputGroupInput,
} from "@/components/ui/input-group";
import { Label } from "@/components/ui/label";
import { resolveReturnUrl } from "@/routes/-login/return-url";

/**
 * 密码登录表单。外壳由页面给，这里只管字段与提交。
 *
 * 成功后整页跳转而不是路由跳转：鉴权态变化必须作废 SSR 与查询缓存，整页加载是唯一可靠的时机。
 *
 * 登录失败挂在提交按钮上方而不是某个字段下 —— 后端不会告诉我们错的是用户名还是密码，挂在字段下
 * 等于替它猜一个。
 */
export function LoginForm({
  initialError,
  returnUrl,
}: {
  initialError?: string;
  returnUrl?: string;
}) {
  const L = useLocalization();
  const [userName, setUserName] = useState("");
  const [password, setPassword] = useState("");
  const [revealed, setRevealed] = useState(false);
  const [error, setError] = useState<string | undefined>(initialError);
  const [pending, setPending] = useState(false);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setPending(true);
    try {
      const res = await loginWithPasswordFn({ data: { userName, password } });
      if (res.ok) {
        window.location.assign(resolveReturnUrl(returnUrl));
      } else {
        setError(res.error);
      }
    } finally {
      setPending(false);
    }
  };

  return (
    <form onSubmit={(event) => void submit(event)} className="flex flex-col gap-5">
      <div className="flex flex-col gap-1.5">
        <Label htmlFor="login-username">{L("App::Login:UserName")}</Label>
        <Input
          id="login-username"
          autoComplete="username"
          value={userName}
          onChange={(event) => setUserName(event.target.value)}
        />
      </div>
      <div className="flex flex-col gap-1.5">
        <Label htmlFor="login-password">{L("App::Login:Password")}</Label>
        <InputGroup>
          <InputGroupInput
            id="login-password"
            type={revealed ? "text" : "password"}
            // 切成 text 时也保留：浏览器密码管理器靠它认字段
            autoComplete="current-password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
          />
          <InputGroupAddon align="inline-end">
            <InputGroupButton
              type="button"
              aria-label={L(revealed ? "App::Login:HidePassword" : "App::Login:ShowPassword")}
              onClick={() => setRevealed((v) => !v)}
            >
              {revealed ? <EyeOff width={14} height={14} /> : <Eye width={14} height={14} />}
            </InputGroupButton>
          </InputGroupAddon>
        </InputGroup>
      </div>
      {error !== undefined && (
        <Alert variant="destructive">
          <AlertDescription>
            {/* 十个 AuthErrorCode 里只有这一个是用户自己能修的，翻成人话；其余
                （exchange_failed / discovery_failed / session_open_failed 之类）是基础设施
                或编程错误，原样显示那个码 —— 它对排障有用，翻译成「登录失败，请重试」反而
                把唯一的线索抹掉了。 */}
            {error === "invalid_credentials"
              ? L("App::Login:InvalidCredentials")
              : `${L("App::Login:Failed")}: ${error}`}
          </AlertDescription>
        </Alert>
      )}
      <Button type="submit" className="w-full" disabled={pending}>
        {L("App::Login:Submit")}
      </Button>
    </form>
  );
}
