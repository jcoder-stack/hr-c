#!/usr/bin/env bash
# 在服务器（/opt/hr-c）上生成私有 CA 与网关证书，产物写到 nginx/tls/，nginx 有了它就多开 443。
#   ./gen-tls.sh hr.example.local                   # 首次：根 CA + 网关证书；可再跟别名或 IP
#   ./gen-tls.sh hr.example.local 10.0.0.10
#   ./gen-tls.sh --renew hr.example.local           # 根 CA 不动，只换网关证书（到期前跑）
# 根 CA 只发给 HR 电脑装一次；网关证书到期换掉不影响 HR 电脑。第一个参数是 HR 访问用的名字，
# 之后 PUBLIC_URL 就改成 https://<它>。
set -euo pipefail

renew=0
[[ "${1:-}" == "--renew" ]] && { renew=1; shift; }
[[ $# -ge 1 ]] || { echo "用法: ./gen-tls.sh [--renew] <域名或IP> [更多域名或IP...]" >&2; exit 1; }

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/nginx/tls"
mkdir -p "$DIR"
umask 077

san=""
for n in "$@"; do
  if [[ "$n" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then san="$san,IP:$n"; else san="$san,DNS:$n"; fi
done
san="${san#,}"

if [[ -f "$DIR/rootCA.pem" && $renew -eq 0 ]]; then
  echo "已有 $DIR/rootCA.pem：根 CA 不重生成（重生成的话所有 HR 电脑都要重装）。只换网关证书请加 --renew" >&2
  exit 1
fi
if [[ ! -f "$DIR/rootCA.pem" ]]; then
  echo "== 生成根 CA（10 年）=="
  openssl req -x509 -newkey rsa:2048 -sha256 -days 3650 -nodes \
    -keyout "$DIR/rootCA-key.pem" -out "$DIR/rootCA.pem" \
    -subj "/CN=HR.C Root CA" \
    -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" >/dev/null 2>&1
fi

# 网关证书不超过 825 天：macOS 对更长的 TLS 服务器证书直接判不信任
echo "== 生成网关证书（820 天）：$san =="
openssl req -new -newkey rsa:2048 -nodes -sha256 \
  -keyout "$DIR/server-key.pem" -out "$DIR/server.csr" -subj "/CN=$1" >/dev/null 2>&1
openssl x509 -req -in "$DIR/server.csr" -CA "$DIR/rootCA.pem" -CAkey "$DIR/rootCA-key.pem" -CAcreateserial \
  -days 820 -sha256 -out "$DIR/server.pem" \
  -extfile <(printf 'subjectAltName=%s\nextendedKeyUsage=serverAuth\nkeyUsage=digitalSignature,keyEncipherment\nbasicConstraints=CA:FALSE\n' "$san") >/dev/null 2>&1
rm -f "$DIR/server.csr" "$DIR/rootCA.srl"
# 对外 HTTPS 端口不是 443 时，http→https 跳转要带端口；端口从 .env 取
ROOT="$(dirname "$(dirname "$DIR")")"
ENV_FILE="$ROOT/.env"
https_port="$(sed -n 's/^HTTPS_PORT=//p' "$ENV_FILE" 2>/dev/null | tr -d ' ' || true)"
suffix=""; [[ -n "$https_port" && "$https_port" != "443" ]] && suffix=":$https_port"
sed "s|^set \$hrc_https_port .*|set \$hrc_https_port \"$suffix\";|" "$(dirname "$DIR")/tls.conf.example" > "$DIR/tls.conf"
# nginx 以非 root 读证书，公开件要可读；私钥只给 root 与容器内的 nginx worker 读
chmod 644 "$DIR/rootCA.pem" "$DIR/server.pem" "$DIR/tls.conf"
chmod 640 "$DIR/server-key.pem" "$DIR/rootCA-key.pem"

# BFF 在 web 容器里按 PUBLIC_URL 取 discovery、换 token，要信任这个根 CA，还要能把域名解析回本机网关。
# 根证书单独放一份到 ca/ 给 web 挂载：nginx/tls/ 里有私钥，不能整个挂进去
mkdir -p "$ROOT/ca" && chmod 755 "$ROOT/ca"
install -m 644 "$DIR/rootCA.pem" "$ROOT/ca/rootCA.pem"
set_env() {
  if grep -q "^$1=" "$ENV_FILE"; then sed -i.bak "s|^$1=.*|$1=$2|" "$ENV_FILE" && rm -f "$ENV_FILE.bak"; else printf '%s=%s\n' "$1" "$2" >> "$ENV_FILE"; fi
}
if [[ -f "$ENV_FILE" ]]; then
  set_env AUTH_EXTRA_CA_FILE /etc/hrc-ca/rootCA.pem
  # 用 IP 访问时容器直接连得到，不用登记域名
  [[ "$1" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]] || set_env GATEWAY_HOST "$1"
else
  echo "没找到 $ENV_FILE：手工在 .env 里加 AUTH_EXTRA_CA_FILE=/etc/hrc-ca/rootCA.pem 与 GATEWAY_HOST=$1" >&2
fi

echo
echo "根证书指纹（发给 HR 核对）："
openssl x509 -in "$DIR/rootCA.pem" -noout -fingerprint -sha256 | sed 's/^/  /'
echo "网关证书到期："
openssl x509 -in "$DIR/server.pem" -noout -enddate | sed 's/^/  /'
cat <<TXT

接下来：
  1. .env 里 PUBLIC_URL 改成 https://$1$suffix（改 PUBLIC_URL 后全员要重新登录一次）
  2. docker compose --env-file .env --env-file secrets.env --profile migrate run --rm migrator   # OpenIddict 客户端的回调地址跟 PUBLIC_URL 走
  3. docker compose --env-file .env --env-file secrets.env up -d   # 重建 host/web/mcp 读新地址，nginx 挂上 443
  4. HR 电脑上（macOS 终端 / Windows PowerShell）各执行一行：
       curl -fsSL http://$1/setup/install.sh | bash
       irm http://$1/setup/install.ps1 | iex
TXT
