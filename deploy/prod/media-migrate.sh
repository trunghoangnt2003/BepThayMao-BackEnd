#!/usr/bin/env bash
# Chép ảnh món cũ từ /opt/bepthaymao/media/mon sang bucket MinIO media/mon (ADR-0022), một lần, chạy lại an toàn.
# URL không đổi (/media/mon/<tên>.webp) nên không sửa database. Thư mục nguồn KHÔNG bị xoá.
# Dùng trên VPS, trong /opt/bepthaymao, sau khi stack mới đã chạy (api đã tạo bucket):
#   bash media-migrate.sh
set -euo pipefail

cd "$(dirname "$0")"
SOURCE=${SOURCE:-/opt/bepthaymao/media/mon}
MC_IMAGE=cgr.dev/chainguard/minio-client@sha256:955cfc89a3fb595fa4424fbcbc667a3852a49d445c4ce7c67c0bd4a6ac60530e
NETWORK=${NETWORK:-bepthaymao_default}

set -a
# shellcheck disable=SC1091
. ./.env
set +a
: "${MINIO_ROOT_USER:?thiếu MINIO_ROOT_USER trong .env}"
: "${MINIO_ROOT_PASSWORD:?thiếu MINIO_ROOT_PASSWORD trong .env}"

if [ ! -d "$SOURCE" ]; then
  echo "Không có $SOURCE: không có ảnh cũ để chuyển."
  exit 0
fi

mc() {
  docker run --rm --network "$NETWORK" -v "$SOURCE:/src:ro" \
    -e "MC_HOST_local=http://${MINIO_ROOT_USER}:${MINIO_ROOT_PASSWORD}@minio:9000" "$MC_IMAGE" "$@"
}

mc mirror --overwrite --exclude ".*" --attr "Cache-Control=public, max-age=31536000, immutable;Content-Type=image/webp" /src local/media/mon

source_count=$(find "$SOURCE" -maxdepth 1 -type f -name '*.webp' | wc -l)
target_count=$(mc ls local/media/mon/ | grep -c '\.webp$' || true)
echo "Nguồn: $source_count ảnh .webp; MinIO media/mon: $target_count ảnh."
if [ "$target_count" -lt "$source_count" ]; then
  echo "Thiếu ảnh trên MinIO, kiểm tra lại trước khi xoá thư mục nguồn." >&2
  exit 1
fi
echo "Xong. Giữ $SOURCE cho tới khi kiểm trang khách hiển thị đủ ảnh."
