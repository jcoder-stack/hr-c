#!/usr/bin/env bash
# 服务器侧部署：校验镜像 → 有新迁移才备份 → 迁移 → 换容器 → 等健康 → 固化版本
set -euo pipefail

# 本机每个 hr-c 镜像只留最近几个版本，供回滚；正在部署的版本与容器在用的镜像始终保留
KEEP_IMAGE_VERSIONS=3

NEW_TAG="${1:-}"
[[ -n "$NEW_TAG" ]] || { echo "用法: ./deploy.sh v1.0.0" >&2; exit 1; }
[[ "$NEW_TAG" != "latest" ]] || { echo "拒绝 latest：回滚时无法确定版本" >&2; exit 1; }

cd "$(dirname "${BASH_SOURCE[0]}")"
set -a; . ./.env; set +a
# 本次部署的版本以 shell 环境变量传递：docker compose 解析变量时环境变量优先于
# --env-file，所以在健康检查通过、.env 落盘新版本之前，即便迁移或换容器失败，
# .env 里的 TAG 仍指向仍在运行的旧版本，不会有人手工 docker compose up -d 时
# 误把半途而废的新版本拉起来
TAG="$NEW_TAG"
export TAG
dc() { docker compose --env-file .env --env-file secrets.env "$@"; }

prune_images() {
  local repo="$REGISTRY/$1" used tag
  used="$(docker ps -a --format '{{.Image}}')"
  docker images "$repo" --format '{{.CreatedAt}}\t{{.Tag}}' | awk -F'\t' '$2 != "<none>"' \
    | sort -r | cut -f2 | tail -n +"$((KEEP_IMAGE_VERSIONS + 1))" \
    | while read -r tag; do
        [[ "$tag" == "$TAG" ]] && continue
        grep -Fxq "$repo:$tag" <<<"$used" && continue
        docker rmi "$repo:$tag" >/dev/null && echo "  已删除 $1:$tag"
      done
}

echo "== 1/8 校验 registry 中存在该版本 =="
for img in hrc-api hrc-web hrc-db-migrator; do
  # registry 若是明文 HTTP；docker manifest 用独立客户端，不读 daemon 的
  # insecure-registries 配置，不加 --insecure 会报 "no such manifest"（易被误读成镜像不存在）
  docker manifest inspect --insecure "$REGISTRY/$img:$TAG" >/dev/null 2>&1 \
    || { echo "registry 中没有 $img:$TAG" >&2; exit 1; }
done

echo "== 2/8 检查待应用迁移 =="
docker pull -q "$REGISTRY/hrc-db-migrator:$TAG"
IN_IMAGE="$(docker run --rm --entrypoint cat "$REGISTRY/hrc-db-migrator:$TAG" /app/migrations.txt | sort)"
# db 必须先起来：不在跑时读不到迁移历史，会把全部迁移当成待应用，随后的预发布备份也无处 pg_dump
dc up -d --wait db
APPLIED="$(dc exec -T db psql -U "$DB_USER" -d "$DB_NAME" -At \
  -c 'select "MigrationId" from "__EFMigrationsHistory"' 2>/dev/null | sort || true)"
PENDING="$(comm -23 <(printf '%s\n' "$IN_IMAGE") <(printf '%s\n' "$APPLIED") | sed '/^$/d')"
if [[ -n "$PENDING" ]]; then
  echo "本次带 $(printf '%s\n' "$PENDING" | wc -l | tr -d ' ') 条新迁移，先备份："
  printf '  %s\n' $PENDING
  ./backup.sh prerelease
else
  echo "无新迁移，跳过备份"
fi

echo "== 3/8 记录旧版本 =="
grep '^TAG=' .env > .env.prev || true

echo "== 4/8 拉取镜像 =="
dc pull

echo "== 5/8 执行迁移 =="
dc --profile migrate run --rm migrator

echo "== 6/8 换容器并等待健康 =="
dc up -d
for _ in $(seq 1 40); do
  ok=1
  for svc in db host web; do
    cid="$(dc ps -q "$svc")"
    [[ "$(docker inspect --format '{{.State.Health.Status}}' "$cid")" == healthy ]] || ok=0
  done
  (( ok == 1 )) && break
  sleep 5
done
(( ok == 1 )) || { echo "等待健康超时，检查 dc logs host" >&2; exit 1; }
# nginx 启动时把 host、web 解析成固定 IP 并一直沿用；容器重建换了 IP 就会 502，换完容器要让它重新解析
dc exec -T nginx nginx -s reload

echo "== 7/8 固化新版本到 .env =="
sed -i "s|^TAG=.*|TAG=$TAG|" .env

echo "== 8/8 清理旧镜像（每个只留最近 $KEEP_IMAGE_VERSIONS 个版本）=="
# 清理失败不影响已完成的部署
for img in hrc-api hrc-web hrc-db-migrator; do
  prune_images "$img" || echo "  清理 $img 旧镜像失败，可稍后手工 docker rmi" >&2
done

echo
echo "已部署 $TAG（上一版本：$(cut -d= -f2 .env.prev 2>/dev/null || echo 未知)）"
echo "回滚：./deploy.sh <上一版本>"
