#!/usr/bin/env bash
# 只发布 MCP server 一个服务，不动主站。用法：./deploy-mcp.sh v0.1.0（在 /opt/hr-c 执行）
set -euo pipefail
# 本机 hrc-mcp 镜像只留最近几个版本，供回滚；正在部署的版本与容器在用的镜像始终保留
KEEP_IMAGE_VERSIONS=3
# 不能叫 TAG：source .env 会用主站的 TAG 把它覆盖掉
NEW_MCP_TAG="${1:?用法: deploy-mcp.sh <mcp-tag>}"
cd "$(dirname "$0")"
source .env
REGISTRY="${REGISTRY:?.env 缺 REGISTRY}"
dc() { docker compose --env-file .env --env-file secrets.env --profile mcp "$@"; }

echo "== 1/5 校验 registry 中存在 hrc-mcp:$NEW_MCP_TAG =="
docker manifest inspect --insecure "$REGISTRY/hrc-mcp:$NEW_MCP_TAG" >/dev/null 2>&1 \
  || { echo "registry 里没有 hrc-mcp:$NEW_MCP_TAG，先在开发机跑 release-mcp.sh" >&2; exit 1; }

echo "== 2/5 写入 .env 的 MCP_TAG =="
if grep -q '^MCP_TAG=' .env; then
  sed -i "s/^MCP_TAG=.*/MCP_TAG=$NEW_MCP_TAG/" .env
else
  echo "MCP_TAG=$NEW_MCP_TAG" >> .env
fi
# compose 解析变量时进程环境优先于 --env-file，显式导出，免得环境里残留的旧值盖过刚写进 .env 的
export MCP_TAG="$NEW_MCP_TAG"

echo "== 3/5 拉取并重建 mcp =="
dc pull mcp
dc up -d mcp

echo "== 4/5 等待健康 =="
healthy=0
for _ in $(seq 1 24); do
  cid="$(dc ps -q mcp)"
  [[ -n "$cid" && "$(docker inspect --format '{{.State.Health.Status}}' "$cid")" == healthy ]] && { healthy=1; break; }
  sleep 5
done
(( healthy == 1 )) || { echo "mcp 两分钟内未健康，看日志：docker compose --profile mcp logs mcp" >&2; exit 1; }
echo "mcp 已就绪：$NEW_MCP_TAG"

echo "== 5/5 清理旧镜像（只留最近 $KEEP_IMAGE_VERSIONS 个版本）=="
prune_images() {
  local repo="$REGISTRY/hrc-mcp" used tag
  used="$(docker ps -a --format '{{.Image}}')"
  docker images "$repo" --format '{{.CreatedAt}}\t{{.Tag}}' | awk -F'\t' '$2 != "<none>"' \
    | sort -r | cut -f2 | tail -n +"$((KEEP_IMAGE_VERSIONS + 1))" \
    | while read -r tag; do
        [[ "$tag" == "$NEW_MCP_TAG" ]] && continue
        grep -Fxq "$repo:$tag" <<<"$used" && continue
        docker rmi "$repo:$tag" >/dev/null && echo "  已删除 hrc-mcp:$tag"
      done
}
# 清理失败不影响已完成的发布
prune_images || echo "  清理 hrc-mcp 旧镜像失败，可稍后手工 docker rmi" >&2
