#!/usr/bin/env bash
# HR.C 客户端一行安装（macOS / Linux）：装根证书 → 把 MCP 登记进本机已装的客户端（Claude Code、Codex）。
# 网关按请求地址填好 __HRC_HOST__ / __HRC_SCHEME__ 后提供，HR 直接：
#   curl -fsSL http://<HR.C 地址>/setup/install.sh | bash
# 本机一个客户端都没有时脚本只装证书并打印 MCP 地址；要顺带装 Claude Code 加 --claude：
#   curl -fsSL http://<HR.C 地址>/setup/install.sh | bash -s -- --claude
# 网关的 HTTPS 端口不是 443 时，把 HTTPS 地址作为参数传入：
#   curl -fsSL http://<HR.C 地址>:8088/setup/install.sh | bash -s https://<HR.C 地址>:8443
set -euo pipefail

HRC_HOST="__HRC_HOST__"
HRC_SCHEME="__HRC_SCHEME__"
HRC_URL=""; INSTALL_CLAUDE=0
for a in "$@"; do
  case "$a" in --claude) INSTALL_CLAUDE=1 ;; *) HRC_URL="$a" ;; esac
done
if [[ -z "$HRC_URL" ]]; then
  if [[ "$HRC_HOST" == *:* ]]; then
    echo "网关地址带端口，脚本猜不出 HTTPS 端口，请把 HTTPS 地址作为参数传入：… | bash -s https://主机:端口" >&2
    exit 1
  fi
  HRC_URL="https://$HRC_HOST"
fi
HRC_URL="${HRC_URL%/}"
MCP_URL="$HRC_URL/mcp"

say() { printf '\n== %s ==\n' "$1"; }
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

say "1/3 根证书"
curl -fsSL "$HRC_SCHEME://$HRC_HOST/setup/rootCA.pem" -o "$tmp/hrc-rootCA.pem"
openssl x509 -in "$tmp/hrc-rootCA.pem" -noout -subject -fingerprint -sha256 | sed 's/^/  /'
case "$(uname -s)" in
  Darwin)
    if security verify-cert -q -L -c "$tmp/hrc-rootCA.pem" >/dev/null 2>&1; then
      echo "  已在系统信任列表里，跳过"
    else
      echo "  写入系统钥匙串需要本机管理员密码："
      sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain "$tmp/hrc-rootCA.pem"
      echo "  已装入系统钥匙串"
    fi ;;
  Linux)
    if [[ -d /usr/local/share/ca-certificates ]]; then
      sudo cp "$tmp/hrc-rootCA.pem" /usr/local/share/ca-certificates/hrc-rootCA.crt && sudo update-ca-certificates >/dev/null
    elif [[ -d /etc/pki/ca-trust/source/anchors ]]; then
      sudo cp "$tmp/hrc-rootCA.pem" /etc/pki/ca-trust/source/anchors/hrc-rootCA.pem && sudo update-ca-trust
    else
      echo "不认识的发行版，请手工把根证书加入系统信任后重跑" >&2; exit 1
    fi
    echo "  已装入系统信任" ;;
  *) echo "不支持的系统：$(uname -s)（Windows 请在 PowerShell 里用 install.ps1）" >&2; exit 1 ;;
esac

say "2/3 登记 MCP"
export PATH="$HOME/.local/bin:$PATH"
registered=0
if [[ $INSTALL_CLAUDE -eq 1 ]] && ! command -v claude >/dev/null 2>&1; then
  echo "  安装 Claude Code…"
  # 安装脚本另存后再执行：本脚本自己就是从管道读进来的，直接 | bash 会吃掉剩余内容
  curl -fsSL https://claude.ai/install.sh -o "$tmp/claude-install.sh"
  bash "$tmp/claude-install.sh" </dev/null
  command -v claude >/dev/null 2>&1 || { echo "Claude Code 装完后仍找不到 claude 命令，请新开一个终端重跑本脚本" >&2; exit 1; }
fi
if command -v claude >/dev/null 2>&1; then
  # 用户级配置：在任何目录打开 claude 都能用；重复执行本脚本只会覆盖同名条目
  claude mcp remove --scope user hrc >/dev/null 2>&1 </dev/null || true
  claude mcp add --scope user --transport http hrc "$MCP_URL" </dev/null >/dev/null
  line="$(claude mcp list </dev/null 2>/dev/null | grep -E '^hrc: ' || true)"
  if [[ "$line" == *Connected* || "$line" == *"Needs authentication"* ]]; then
    echo "  Claude Code：已登记并连上。运行 claude，输入 /mcp，选 hrc 登录一次"
  else
    echo "  Claude Code：已登记，但连接检查未通过：${line:-无输出}"
  fi
  registered=1
fi
if command -v codex >/dev/null 2>&1; then
  codex mcp remove hrc >/dev/null 2>&1 </dev/null || true
  # codex mcp add 探测到 OAuth 会当场打开浏览器登录并等回调，所以不能重定向输出；HR 在浏览器里登录完它才返回
  echo "  Codex：登记后会立刻打开浏览器，用 HR.C 账号登录一次"
  codex mcp add hrc --url "$MCP_URL" </dev/null
  registered=1
fi
if [[ $registered -eq 0 ]]; then
  echo "  本机没有找到 Claude Code 或 Codex。要装 Claude Code 就在命令末尾加 --claude 重跑"
fi

cat <<TXT

== 3/3 其他客户端 ==
MCP 地址（Streamable HTTP，OAuth 登录，不填 Header）：
  $MCP_URL
WorkBuddy：连接器 → 自定义 MCP，在 mcpServers 里加：
  "hrc": { "type": "streamableHttp", "url": "$MCP_URL" }
豆包工作：技能·连接器·伙伴 → 新建自定义连接器，传输类型 Streamable HTTP，服务器 URL 填上面的地址
不走 OAuth 登录、或授权老是中途失效：在 HR.C【个人中心】→【MCP 密钥】新建一把，照页面给出的配置以 Header 方式填进客户端

完成。首次使用时浏览器会弹出 HR.C 登录页，用自己的账号登录一次即可。
TXT
