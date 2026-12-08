#!/usr/bin/env bash
# 构建并推送 MCP server 镜像，与主站 release.sh 无关。用法：./etc/deploy/release-mcp.sh v0.1.0
# 在仓库根执行；构建上下文是仓库根（Dockerfile.mcp 只 COPY mcp/ 下的文件）。
set -euo pipefail
TAG="${1:?用法: release-mcp.sh <mcp-tag>，如 v0.1.0}"
REGISTRY="${REGISTRY:?请设置 REGISTRY，例如 registry.example.com:5000}"
STAMP="$(date +%Y%m%d-%H%M%S)"
cd "$(dirname "$0")/../.."

if [[ -n "$(git status --porcelain -- mcp)" ]]; then
  echo "mcp/ 有未提交改动，先提交" >&2; exit 1
fi

# buildx 走 buildkit，不读 Docker daemon 的 insecure-registries；registry 若是明文 HTTP，
# 用默认 builder 直接 --push 会失败在 "server gave HTTP response to HTTPS client"。
# 这里用一个带 http=true 配置的专用 builder，首次运行时创建，之后复用；与 release.sh 用同一个 builder。
BUILDER="${BUILDER:-hr-c}"
if ! docker buildx inspect "$BUILDER" >/dev/null 2>&1; then
  echo "创建 buildx builder $BUILDER（允许明文 registry $REGISTRY）"
  CFGDIR="$(mktemp -d)"
  printf '[registry."%s"]\n  http = true\n' "$REGISTRY" > "$CFGDIR/buildkitd.toml"
  docker buildx create --name "$BUILDER" --driver docker-container --config "$CFGDIR/buildkitd.toml" >/dev/null
  rm -rf "$CFGDIR"
fi

echo "== 1/3 构建并推送 $REGISTRY/hrc-mcp:$TAG =="
docker buildx build --builder "$BUILDER" --platform linux/amd64 \
  -t "$REGISTRY/hrc-mcp:$TAG" -t "$REGISTRY/hrc-mcp:$STAMP" \
  -f etc/deploy/Dockerfile.mcp . --push

echo "== 2/3 打 tag mcp-$TAG =="
git tag -a "mcp-$TAG" -m "release mcp $TAG"
git push origin "mcp-$TAG"

echo "== 3/3 完成：服务器上执行 ./deploy-mcp.sh $TAG =="
