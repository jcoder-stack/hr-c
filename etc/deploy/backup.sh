#!/usr/bin/env bash
# 分层保留 + 总量硬上限 + 写入前磁盘预检（spec §8）
#   daily      业务数据，排除附件内容，cron 每日调用
#   prerelease 同上，deploy.sh 在有新迁移时调用
#   blobs      仅附件，cron 每月调用
set -euo pipefail

KIND="${1:-daily}"
case "$KIND" in daily|prerelease|blobs) ;; *) echo "用法: ./backup.sh [daily|prerelease|blobs]" >&2; exit 1;; esac

cd "$(dirname "${BASH_SOURCE[0]}")"
set -a; . ./.env; set +a
BK="${BACKUP_DIR:-/opt/hr-c/backups}"
BLOB='public."AbpBlobs"'
mkdir -p "$BK/$KIND"

dcx() { docker compose --env-file .env --env-file secrets.env exec -T db "$@"; }

# 预检：备份把磁盘写满会让 PostgreSQL 直接不可写，比少一份备份糟得多
LAST=$(find "$BK" -name '*.dump' -printf '%s\n' 2>/dev/null | sort -n | tail -1)
LAST=${LAST:-0}
FREE=$(df -B1 --output=avail "$BK" | tail -1)
if (( FREE < LAST * 2 )); then
  echo "备份盘余量不足（剩 $((FREE/1024/1024))MB，最大转储 $((LAST/1024/1024))MB），跳过本次备份" >&2
  exit 1
fi

STAMP=$(date +%Y%m%d-%H%M%S)
OUT="$BK/$KIND/$KIND-$STAMP.dump"
TMP="$OUT.tmp"
# 重定向在 pg_dump 运行前就会创建 $TMP：先落临时文件，退出码为 0 且非空才
# mv 成最终名字，避免 pg_dump 失败时留下一个看起来是最新、实则 0 字节或半截的转储
if [[ "$KIND" == blobs ]]; then
  DUMP_OK=1
  dcx pg_dump -U "$DB_USER" -d "$DB_NAME" -Fc --table="$BLOB" > "$TMP" || DUMP_OK=0
else
  DUMP_OK=1
  dcx pg_dump -U "$DB_USER" -d "$DB_NAME" -Fc --exclude-table-data="$BLOB" > "$TMP" || DUMP_OK=0
fi
if (( DUMP_OK == 0 )) || [[ ! -s "$TMP" ]]; then
  rm -f "$TMP"
  echo "pg_dump 失败或产出为空，未写入 $OUT" >&2
  exit 1
fi
mv "$TMP" "$OUT"
echo "已写入 $OUT（$(du -h "$OUT" | cut -f1)）"

# 周日转存周备，每月 1 日转存月备
if [[ "$KIND" == daily ]]; then
  [[ $(date +%u) == 7 ]]  && { mkdir -p "$BK/weekly";  cp "$OUT" "$BK/weekly/weekly-$STAMP.dump"; }
  [[ $(date +%d) == 01 ]] && { mkdir -p "$BK/monthly"; cp "$OUT" "$BK/monthly/monthly-$STAMP.dump"; }
fi

prune_count() {  # $1=子目录 $2=保留份数
  [[ -d "$BK/$1" ]] || return 0
  ls -1t "$BK/$1"/*.dump 2>/dev/null | tail -n "+$(($2+1))" | xargs -r rm -f
}
prune_count daily 7
prune_count weekly 4
prune_count monthly 6
prune_count prerelease 3
prune_count blobs 2

# 总量硬上限：份数达标后仍超限就从最旧的继续删
CAP_KB=$(( ${BACKUP_CAP_GB:-10} * 1024 * 1024 ))
while (( $(du -sk "$BK" | cut -f1) > CAP_KB )); do
  oldest=$(ls -1t "$BK"/*/*.dump 2>/dev/null | tail -1)
  [[ -n "$oldest" ]] || break
  echo "超出总量上限 ${BACKUP_CAP_GB:-10}GB，删除 $oldest" >&2
  rm -f "$oldest"
done
