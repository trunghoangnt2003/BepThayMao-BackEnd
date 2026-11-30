#!/usr/bin/env bash
# Chạy trên VPS qua SSH từ GitHub Actions (ADR-0020). Dùng: deploy.sh backend|frontend <registry> <sha>
set -euo pipefail
PART=$1 REGISTRY=$2 SHA=$3
ROOT=/opt/bepthaymao
SRC=$(cd "$(dirname "$0")" && pwd)
cd "$ROOT"

# Deploy backend và frontend có thể chạy cùng lúc (concurrency GitHub tách theo repo): khóa để chạy lần lượt.
exec 9>"$ROOT/.deploy.lock"
flock -w 900 9

[ -f .env ] || { echo "Thiếu $ROOT/.env" >&2; exit 1; }
if [ "$PART" = backend ] && [ "$SRC" != "$ROOT" ]; then
  install -m 644 "$SRC/compose.yml" compose.yml
  install -d traefik
  install -m 644 "$SRC/traefik/dynamic.yml" traefik/dynamic.yml
  install -m 755 "$SRC/deploy.sh" deploy.sh
fi
[ -f compose.yml ] || { echo "Chưa có compose.yml: deploy backend trước." >&2; exit 1; }

touch images.env
cp images.env images.env.next
set_image() { sed -i "/^$1=/d" images.env.next; echo "$1=$2" >> images.env.next; }
case $PART in
  backend)
    set_image API_IMAGE "$REGISTRY/bepthaymao-api:$SHA"
    set_image WORKER_IMAGE "$REGISTRY/bepthaymao-worker:$SHA"
    # Lần đầu chưa có frontend: dùng tag latest mà workflow frontend đã đẩy.
    grep -q '^CUSTOMER_IMAGE=' images.env.next || set_image CUSTOMER_IMAGE "$REGISTRY/bepthaymao-customer:latest"
    grep -q '^ADMIN_IMAGE=' images.env.next || set_image ADMIN_IMAGE "$REGISTRY/bepthaymao-admin:latest"
    apps="api worker" ;;
  frontend)
    set_image CUSTOMER_IMAGE "$REGISTRY/bepthaymao-customer:$SHA"
    set_image ADMIN_IMAGE "$REGISTRY/bepthaymao-admin:$SHA"
    apps="customer admin" ;;
  *) echo "Tham số đầu phải là backend hoặc frontend." >&2; exit 2 ;;
esac

dc() { local images=$1; shift; docker compose --env-file .env --env-file "$images" -f compose.yml "$@"; }

# shellcheck disable=SC2086 # $apps là danh sách service, cố ý tách từ
dc images.env.next pull $apps
dc images.env.next up -d --wait postgres redis rabbitmq traefik

if [ "$PART" = backend ]; then
  # Chỉ lùi image khi lỗi, không lùi migration (có thể mất dữ liệu).
  dc images.env.next run --rm migrate || { echo "Migration lỗi, không rollout." >&2; exit 1; }
fi

dc images.env.next up -d --remove-orphans

# Image .NET chiseled không có shell/curl: kiểm sức khỏe từ container traefik (alpine, có wget).
ready() {
  for _ in $(seq 1 30); do
    if dc images.env.next exec -T traefik sh -c \
      'wget -qO- http://api:8080/health/ready && wget -qO- http://customer:4000/healthz && wget -qO- http://admin:8080/healthz' >/dev/null 2>&1 \
      && [ "$(docker inspect -f '{{.State.Running}}' "$(dc images.env.next ps -q worker)")" = true ]; then
      return 0
    fi
    sleep 5
  done
  return 1
}

if ready; then
  mv images.env.next images.env
  docker image prune -af --filter until=168h >/dev/null
  echo "Deploy $PART xong: $SHA"
else
  echo "Dịch vụ không sẵn sàng sau 150s." >&2
  # shellcheck disable=SC2086
  dc images.env.next logs --tail=80 $apps >&2 || true
  if [ -s images.env ]; then
    dc images.env up -d --remove-orphans
    echo "Đã quay lại image trước." >&2
  fi
  exit 1
fi
