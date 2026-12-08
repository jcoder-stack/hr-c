#!/usr/bin/env bash
# 首次部署前在**服务器**上跑一次：生成 .env、secrets.env、secrets/openiddict.pfx。
# 跑完就可以 ./deploy.sh 了；之后的每次发布都不再需要它。
# 配置与口令都只存在于这台机器，不经过任何中转。
#
#   cd /opt/hr-c && ./bootstrap.sh
#
# 只改下面这段，或用环境变量覆盖：
#   DB_NAME=AttendanceHost ./bootstrap.sh
set -euo pipefail

# ── 改这里 ────────────────────────────────────────────────────────────────
REGISTRY="${REGISTRY:?请设置 REGISTRY，例如 registry.example.com:5000}"
COMPOSE_NAME="${COMPOSE_NAME:-hrc}"
TAG="${TAG:?请设置要部署的镜像版本 TAG}"
HTTP_PORT="${HTTP_PORT:-80}"
HTTPS_PORT="${HTTPS_PORT:-443}"

DB_NAME="${DB_NAME:-AttendanceHost}"
DB_USER="${DB_USER:-hrapp}"

# 浏览器访问的地址。末尾不要带斜杠，脚本会替你去掉
PUBLIC_URL="${PUBLIC_URL:?请设置 PUBLIC_URL，例如 https://hr.example.com}"

# 必须与 pgdata 不在同一个卷或分区：备份写满分区会让 PostgreSQL 直接不可写
BACKUP_DIR="${BACKUP_DIR:-/mnt/backup/hr-c}"
BACKUP_CAP_GB="${BACKUP_CAP_GB:-10}"
# ──────────────────────────────────────────────────────────────────────────

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PUBLIC_URL="${PUBLIC_URL%/}"

echo "== 1/4 前置检查 =="
command -v openssl >/dev/null || { echo "缺 openssl" >&2; exit 1; }
[[ -f "$DIR/docker-compose.yml" ]] || { echo "$DIR 里没有 docker-compose.yml —— 这个脚本要放在部署目录里跑" >&2; exit 1; }

# 口令一旦用于加密就不能重生成：StringEncryption 换了口令，库里已加密的数据就再也读不出来。
# 所以这个脚本只负责「第一次」，已有产物一律不覆盖。
for f in "$DIR/.env" "$DIR/secrets.env" "$DIR/secrets/openiddict.pfx"; do
  [[ -e "$f" ]] && { echo "已存在：$f" >&2; echo "口令不可重生成（换了 StringEncryption 口令，已加密的数据读不出来）。确实要重来的话，先人工把这三个文件挪走" >&2; exit 1; }
done
mkdir -p "$DIR/secrets"

echo "== 2/4 生成口令 =="
gen() { openssl rand -base64 32 | tr -d '\n'; }
DB_PASSWORD="$(gen)"
CERT_PASS="$(gen)"
ENCRYPT_PASS="$(gen)"
SESSION_SECRET="$(gen)"
echo "  4 个口令已生成（不回显，值只写进 secrets.env）"

echo "== 3/4 写配置 =="
cat > "$DIR/.env" <<EOF
REGISTRY=$REGISTRY
COMPOSE_NAME=$COMPOSE_NAME
TAG=$TAG
HTTP_PORT=$HTTP_PORT
HTTPS_PORT=$HTTPS_PORT

DB_NAME=$DB_NAME
DB_USER=$DB_USER

PUBLIC_URL=$PUBLIC_URL

BACKUP_DIR=$BACKUP_DIR
BACKUP_CAP_GB=$BACKUP_CAP_GB
EOF

umask 077
cat > "$DIR/secrets.env" <<EOF
DB_PASSWORD=$DB_PASSWORD
AuthServer__CertificatePassPhrase=$CERT_PASS
StringEncryption__DefaultPassPhrase=$ENCRYPT_PASS
AUTH_SESSION_SECRET=$SESSION_SECRET
EOF
chmod 600 "$DIR/secrets.env"
echo "  .env"
echo "  secrets.env (600)"

echo "== 4/4 生成 openiddict.pfx =="
# OpenIddict 要的是一个带私钥的 PKCS#12，自签即可。用 openssl 而不是 dotnet dev-certs：
# 这台机器只跑 Docker，没有 .NET SDK，也拉不到 sdk 镜像。
# 口令用刚生成的那个——只换 secrets.env 不换 pfx 的话，旧口令仍能打开旧证书，等于没换。
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
openssl req -x509 -newkey rsa:2048 -sha256 -days 3650 -nodes \
  -keyout "$TMP/k.pem" -out "$TMP/c.pem" -subj "/CN=openiddict" 2>/dev/null
openssl pkcs12 -export -out "$DIR/secrets/openiddict.pfx" \
  -inkey "$TMP/k.pem" -in "$TMP/c.pem" -passout pass:"$CERT_PASS" 2>/dev/null
chmod 600 "$DIR/secrets/openiddict.pfx"
umask 022
echo "  secrets/openiddict.pfx (600)"

cat <<EOF

生成完毕，都在 $DIR。下一步：

  ./deploy.sh $TAG

首次启动要盯一眼 host 容器的日志：证书或口令不对会直接抛
AbpInitializationException，不会静默降级。

  docker compose --env-file .env logs -f host

EOF
