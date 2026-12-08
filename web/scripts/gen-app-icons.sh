#!/usr/bin/env bash
# 从 public/favicon.svg 导出安装为桌面应用用的 PNG 图标；favicon 改色或改形后重跑：bash scripts/gen-app-icons.sh
# 需要 rsvg-convert（macOS：brew install librsvg）。
set -euo pipefail
cd "$(dirname "$0")/../public"
command -v rsvg-convert >/dev/null || { echo "需要 rsvg-convert（brew install librsvg）" >&2; exit 1; }

rsvg-convert -w 192 -h 192 -o icon-192.png favicon.svg
rsvg-convert -w 512 -h 512 -o icon-512.png favicon.svg

# maskable 与 apple-touch-icon 由系统自己裁成圆或圆角方：底色铺满、去掉圆角，
# 图形缩进安全区（中心直径 80% 的圆），否则圆环会被裁掉一截
full_bleed() {
  sed -e 's/ rx="16"//' \
      -e "s|<path |<path transform=\"translate(32 32) scale($1) translate(-32 -32)\" |" favicon.svg
}
full_bleed 0.72 | rsvg-convert -w 512 -h 512 -o icon-maskable-512.png
full_bleed 0.8 | rsvg-convert -w 180 -h 180 -o apple-touch-icon.png
