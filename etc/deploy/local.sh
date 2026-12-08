#!/usr/bin/env bash
# 本机容器栈 hrc-local：用当前检出构建镜像并在本机跑一套完整的 HR.C（含 MCP），给本地验收与真实客户端测试用。
#
#   etc/deploy/local.sh init [--from <旧部署目录>]   # 首次：生成配置、口令、签名证书、HTTPS 证书
#   etc/deploy/local.sh build [tag]                  # 从当前检出构建 api / migrator / web / mcp，tag 默认是当前提交
#   etc/deploy/local.sh deploy [tag]                 # 备份 → 迁移 → 换容器 → 等健康
#   etc/deploy/local.sh backup                       # 每个库各存一份 pg_dump 自定义格式（手动备份不轮换；部署前的自动备份只留最近几份）
#   etc/deploy/local.sh restore <备份目录> --yes     # 用 backup 的产物覆盖本机库
#   etc/deploy/local.sh ps | logs [服务] | down
#
# 运行目录默认 ~/.hrc/hrc-local（HRC_LOCAL_DIR 可改）：.env、secrets.env、证书与备份都在这里，不进仓库，
# 也不要放在 /private/tmp 一类会被系统清理的地方——证书与口令丢了，在跑的容器一重启就起不来。
set -euo pipefail

DEPLOY="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$DEPLOY/../.." && pwd)"
DIR="${HRC_LOCAL_DIR:-$HOME/.hrc/hrc-local}"
HTTP_PORT="${HTTP_PORT:-8090}"
HTTPS_PORT="${HTTPS_PORT:-8444}"
# 本机客户端与容器里的 BFF 都按这个地址访问。默认用 hrc.localhost：macOS 把 *.localhost 解析到本机，换网络、IP 变了都不用改；
# 容器里由 gen-tls.sh 写的 GATEWAY_HOST 指回宿主机。要让局域网别的电脑也能连，设 HRC_LOCAL_HOST 为本机 IP
HOST_ADDR="${HRC_LOCAL_HOST:-hrc.localhost}"
# 技术常量：保留最近几份备份、等健康的最长秒数
BACKUP_KEEP="${BACKUP_KEEP:-10}"
HEALTH_WAIT_SECONDS=300

die() { echo "$*" >&2; exit 1; }
dc() {
  docker compose --project-directory "$DIR" -f "$DIR/docker-compose.yml" -f "$DIR/docker-compose.local.yml" \
    --env-file "$DIR/.env" --env-file "$DIR/secrets.env" "$@"
}
env_get() { sed -n "s/^$1=//p" "$2" | tail -1; }
set_env() {
  if grep -q "^$1=" "$DIR/.env"; then sed -i.bak "s|^$1=.*|$1=$2|" "$DIR/.env" && rm -f "$DIR/.env.bak"; else printf '%s=%s\n' "$1" "$2" >> "$DIR/.env"; fi
}
default_tag() { git -C "$REPO" rev-parse --short HEAD; }
require_init() { [[ -f "$DIR/secrets.env" ]] || die "还没初始化：先跑 etc/deploy/local.sh init"; }

# 仓库里的部署文件以仓库为准，每次 init / deploy 都覆盖；口令、证书、备份不在其中，不会被动到
sync_static() {
  mkdir -p "$DIR/nginx/setup"
  cp "$DEPLOY/docker-compose.yml" "$DEPLOY/docker-compose.local.yml" \
     "$DEPLOY/bootstrap.sh" "$DEPLOY/gen-tls.sh" "$DIR/"
  cp "$DEPLOY/nginx/hr.conf" "$DEPLOY/nginx/mcp-as-alias.inc" "$DEPLOY/nginx/tls.conf.example" "$DIR/nginx/"
  cp -R "$DEPLOY/nginx/setup/." "$DIR/nginx/setup/"
}

make_pfx() {
  # 与 bootstrap.sh 同法：自签带私钥的 PKCS#12，口令取 secrets.env 里现有的那个
  local pass tmp
  pass="$(env_get AuthServer__CertificatePassPhrase "$DIR/secrets.env")"
  [[ -n "$pass" ]] || die "secrets.env 里没有 AuthServer__CertificatePassPhrase"
  tmp="$(mktemp -d)"
  openssl req -x509 -newkey rsa:2048 -sha256 -days 3650 -nodes -keyout "$tmp/k.pem" -out "$tmp/c.pem" -subj "/CN=openiddict" 2>/dev/null
  mkdir -p "$DIR/secrets"
  ( umask 077; openssl pkcs12 -export -out "$DIR/secrets/openiddict.pfx" -inkey "$tmp/k.pem" -in "$tmp/c.pem" -passout pass:"$pass" 2>/dev/null )
  rm -rf "$tmp"
}

cmd_init() {
  local from=""
  [[ "${1:-}" == "--from" ]] && { from="${2:?--from 后面要跟旧部署目录}"; }
  [[ -e "$DIR/secrets.env" ]] && die "$DIR 已初始化过。口令不可重生成（换了加密口令，库里已加密的数据读不出来）；要重来先人工挪走这个目录"
  command -v openssl >/dev/null || die "缺 openssl"
  mkdir -p "$DIR" && chmod 700 "$DIR"
  sync_static
  local url="https://$HOST_ADDR:$HTTPS_PORT"

  if [[ -n "$from" ]]; then
    # 接手旧部署：口令必须沿用，库里的数据才读得出来；签名证书丢了可以重生成，代价是已签发的令牌全部失效
    [[ -f "$from/.env" && -f "$from/secrets.env" ]] || die "$from 里没有 .env / secrets.env"
    cp "$from/.env" "$DIR/.env"
    ( umask 077; cp "$from/secrets.env" "$DIR/secrets.env" ); chmod 600 "$DIR/secrets.env"
    set_env COMPOSE_NAME hrc-local
    set_env REGISTRY local
    set_env HTTP_PORT "$HTTP_PORT"
    set_env HTTPS_PORT "$HTTPS_PORT"
    set_env PUBLIC_URL "$url"
    if [[ -f "$from/secrets/openiddict.pfx" ]]; then
      mkdir -p "$DIR/secrets" && cp "$from/secrets/openiddict.pfx" "$DIR/secrets/" && chmod 600 "$DIR/secrets/openiddict.pfx"
    else
      echo "  旧目录没有签名证书，重新生成（已签发的登录令牌会失效，要重新登录）"
      make_pfx
    fi
    [[ -f "$from/nginx/tls/rootCA.pem" && -f "$from/nginx/tls/rootCA-key.pem" ]] && cp -R "$from/nginx/tls" "$DIR/nginx/"
  else
    ( cd "$DIR" && REGISTRY=local COMPOSE_NAME=hrc-local TAG=unset HTTP_PORT="$HTTP_PORT" HTTPS_PORT="$HTTPS_PORT" \
        DB_NAME=AttendanceHost PUBLIC_URL="$url" BACKUP_DIR="$DIR/backups" ./bootstrap.sh >/dev/null )
  fi

  if [[ ! -f "$DIR/nginx/tls/rootCA.pem" ]]; then
    ( cd "$DIR" && ./gen-tls.sh "$HOST_ADDR" localhost 127.0.0.1 | grep -A1 -E "指纹|到期" )
  fi
  # 桌面客户端经 mcp-remote 连本机 MCP 时用 NODE_EXTRA_CA_CERTS 指向这个文件
  mkdir -p "$HOME/.hrc"
  if [[ -f "$HOME/.hrc/rootCA-local.pem" ]] && ! cmp -s "$HOME/.hrc/rootCA-local.pem" "$DIR/nginx/tls/rootCA.pem"; then
    mv "$HOME/.hrc/rootCA-local.pem" "$HOME/.hrc/rootCA-local.pem.bak-$(date +%Y%m%d%H%M%S)"
  fi
  install -m 644 "$DIR/nginx/tls/rootCA.pem" "$HOME/.hrc/rootCA-local.pem"

  cat <<EOF

初始化完成：$DIR（地址 $url）
接下来：
  etc/deploy/local.sh build
  etc/deploy/local.sh deploy
根证书新生成或换过时，浏览器要信任它（需要本机登录密码）：
  sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain ~/.hrc/rootCA-local.pem
EOF
}

cmd_build() {
  local tag="${1:-$(default_tag)}" builder=()
  [[ -f "$REPO/mcp/hrc_mcp/server.py" && -f "$REPO/web/package.json" ]] \
    || die "缺 mcp/ 或 web/ 目录"
  if [[ -n "${BUILDER:-}" ]]; then builder=(--builder "$BUILDER")
  elif docker buildx inspect orbstack >/dev/null 2>&1; then builder=(--builder orbstack); fi
  # --load 把镜像放进本机 docker；用 docker-container 驱动的构建器时不加它，镜像只留在构建缓存里
  ( cd "$REPO"
    docker buildx build ${builder[@]+"${builder[@]}"} --load --target api -t "local/hrc-api:$tag" -f etc/deploy/Dockerfile.backend .
    docker buildx build ${builder[@]+"${builder[@]}"} --load --target migrator -t "local/hrc-db-migrator:$tag" -f etc/deploy/Dockerfile.backend .
    docker buildx build ${builder[@]+"${builder[@]}"} --load --build-arg VITE_APP_TITLE="${VITE_APP_TITLE:-HR.C}" -t "local/hrc-web:$tag" -f etc/deploy/Dockerfile.web web
    docker buildx build ${builder[@]+"${builder[@]}"} --load -t "local/hrc-mcp:$tag" -f etc/deploy/Dockerfile.mcp . )
  echo "已构建 $tag（api / migrator / web / mcp）。部署：etc/deploy/local.sh deploy $tag"
}

wait_healthy() {
  local svc id status waited=0
  for svc in host web mcp; do
    id="$(dc --profile mcp ps -q "$svc")"
    [[ -n "$id" ]] || die "$svc 没起来：etc/deploy/local.sh logs $svc"
    while status="$(docker inspect -f '{{.State.Health.Status}}' "$id" 2>/dev/null)" && [[ "$status" != "healthy" ]]; do
      [[ "$status" == "unhealthy" || $waited -ge $HEALTH_WAIT_SECONDS ]] && die "$svc 状态 $status：etc/deploy/local.sh logs $svc"
      sleep 3; waited=$((waited + 3))
    done
    echo "  $svc healthy"
  done
}

cmd_deploy() {
  require_init
  local tag="${1:-$(default_tag)}" img
  for img in hrc-api hrc-db-migrator hrc-web hrc-mcp; do
    docker image inspect "local/$img:$tag" >/dev/null 2>&1 || die "缺镜像 local/$img:$tag：先跑 etc/deploy/local.sh build $tag"
  done
  sync_static
  if [[ -n "$(dc ps -q db 2>/dev/null)" ]]; then
    echo "== 备份 =="; cmd_backup auto
  fi
  set_env TAG "$tag"
  set_env MCP_TAG "$tag"
  echo "== 迁移 =="
  dc up -d --wait db
  dc --profile migrate run --rm migrator
  echo "== 换容器 =="
  dc --profile mcp up -d --remove-orphans
  wait_healthy
  # nginx 启动时把 host、web 解析成固定 IP 并一直沿用；容器重建换了 IP 就会 502，换完容器要让它重新解析
  dc exec -T nginx nginx -s reload
  echo "已部署 $tag：$(env_get PUBLIC_URL "$DIR/.env")"
}

# 部署前自动备份只留最近几份；手动 backup 放 manual- 目录，不参与轮换——那是有人特意留的还原点，被部署挤掉就找不回了
cmd_backup() {
  require_init
  local auto="${1:-}" user ts dbs db
  user="$(env_get DB_USER "$DIR/.env")"
  ts="$(date +%Y%m%d-%H%M%S)"
  [[ "$auto" == auto ]] || ts="manual-$ts"
  mkdir -p "$DIR/backups/$ts"
  dbs="$(dc exec -T db psql -U "$user" -d postgres -Atc "select datname from pg_database where not datistemplate and datname <> 'postgres'")"
  for db in $dbs; do
    dc exec -T db pg_dump -U "$user" -Fc "$db" > "$DIR/backups/$ts/$db.dump"
    echo "  $db → backups/$ts/$db.dump"
  done
  # macOS 的 head 不认负数行数，按总数算出要删的旧备份
  local all n
  [[ "$auto" == auto ]] || { echo "手动备份不参与轮换：backups/$ts"; return 0; }
  all="$(ls -1d "$DIR"/backups/*/ 2>/dev/null | grep -E '/[0-9]{8}-[0-9]{6}/$' | sort)"
  n=$(( $(printf '%s\n' "$all" | grep -c . || true) - BACKUP_KEEP ))
  [[ $n -gt 0 ]] && printf '%s\n' "$all" | head -n "$n" | while read -r old; do rm -rf "$old"; done
  return 0
}

cmd_restore() {
  require_init
  local src="${1:?用法: local.sh restore <备份目录> --yes}" user f db
  [[ "${2:-}" == "--yes" ]] || die "会覆盖本机库里的数据；确认的话加 --yes"
  [[ -d "$src" ]] || die "没有这个目录：$src"
  user="$(env_get DB_USER "$DIR/.env")"
  dc up -d --wait db
  dc --profile mcp stop host web mcp 2>/dev/null || true
  for f in "$src"/*.dump; do
    db="$(basename "$f" .dump)"
    dc exec -T db psql -U "$user" -d postgres -Atc "select 1 from pg_database where datname = '$db'" | grep -q 1 \
      || dc exec -T db createdb -U "$user" "$db"
    dc exec -T db pg_restore -U "$user" -d "$db" --clean --if-exists --no-owner --role="$user" < "$f"
    echo "  $db ← $f"
  done
  echo "已恢复。接着跑 etc/deploy/local.sh deploy 把应用拉起来（会先补迁移）"
}

case "${1:-}" in
  init) shift; cmd_init "$@" ;;
  build) shift; cmd_build "$@" ;;
  deploy) shift; cmd_deploy "$@" ;;
  backup) cmd_backup ;;
  restore) shift; cmd_restore "$@" ;;
  ps) require_init; dc --profile mcp ps ;;
  logs) require_init; shift; dc --profile mcp logs --tail 200 "$@" ;;
  down) require_init; dc --profile mcp stop ;;
  *) sed -n '2,13p' "$0" | sed 's/^# \{0,1\}//'; exit 1 ;;
esac
