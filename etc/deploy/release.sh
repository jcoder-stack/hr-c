#!/usr/bin/env bash
# Mac 侧发布：校验 → 测试 → 构建 amd64 → 推 registry → 打 git tag
set -euo pipefail

TAG="${1:-}"
[[ -n "$TAG" ]] || { echo "用法: ./etc/deploy/release.sh v1.0.0" >&2; exit 1; }
[[ "$TAG" != "latest" ]] || { echo "拒绝 latest：回滚时无法确定版本" >&2; exit 1; }

REGISTRY="${REGISTRY:?请设置 REGISTRY，例如 registry.example.com:5000}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

echo "== 1/5 校验工作区 =="
[[ -z "$(git status --porcelain)" ]] || { echo "工作区不干净，先提交或暂存" >&2; exit 1; }
git rev-parse -q --verify "refs/tags/$TAG" >/dev/null && { echo "tag $TAG 已存在" >&2; exit 1; }

echo "== 2/5 测试闸 =="
dotnet test JcStack.Attendance/JcStack.Attendance.slnx --nologo -v q
( cd web && bun run typecheck && bun run test )

echo "== 3/5 abp install-libs =="
( cd src/JcStack.AttendanceHost.HttpApi.Host && abp install-libs )

echo "== 4/5 构建并推送 =="
STAMP="$(date +%Y%m%d-%H%M%S)"

# buildx 走 buildkit，不读 Docker daemon 的 insecure-registries；registry 若是明文 HTTP，
# 用默认 builder 直接 --push 会失败在 "server gave HTTP response to HTTPS client"。
# 这里用一个带 http=true 配置的专用 builder，首次运行时创建，之后复用。
BUILDER="${BUILDER:-hr-c}"
if ! docker buildx inspect "$BUILDER" >/dev/null 2>&1; then
  echo "创建 buildx builder $BUILDER（允许明文 registry $REGISTRY）"
  CFGDIR="$(mktemp -d)"
  printf '[registry."%s"]\n  http = true\n' "$REGISTRY" > "$CFGDIR/buildkitd.toml"
  docker buildx create --name "$BUILDER" --driver docker-container --config "$CFGDIR/buildkitd.toml" >/dev/null
  rm -rf "$CFGDIR"
fi

docker buildx build --builder "$BUILDER" --platform linux/amd64 --target api \
  -t "$REGISTRY/hrc-api:$TAG" -t "$REGISTRY/hrc-api:$STAMP" \
  -f etc/deploy/Dockerfile.backend . --push
docker buildx build --builder "$BUILDER" --platform linux/amd64 --target migrator \
  -t "$REGISTRY/hrc-db-migrator:$TAG" -t "$REGISTRY/hrc-db-migrator:$STAMP" \
  -f etc/deploy/Dockerfile.backend . --push
docker buildx build --builder "$BUILDER" --platform linux/amd64 \
  --build-arg VITE_APP_TITLE="${VITE_APP_TITLE:-HR.C}" \
  -t "$REGISTRY/hrc-web:$TAG" -t "$REGISTRY/hrc-web:$STAMP" \
  -f etc/deploy/Dockerfile.web web --push

echo "== 5/5 打 tag =="
git tag -a "$TAG" -m "release $TAG"
git push origin "$TAG"

cat <<EOF

推送完成：$TAG（同时打了时间戳 $STAMP）

下一步，在部署服务器上执行：
  cd /opt/hr-c && ./deploy.sh $TAG
EOF
