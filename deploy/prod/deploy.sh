#!/usr/bin/env bash
# Chạy trên VPS qua SSH từ GitHub Actions (ADR-0020). Dùng: deploy.sh backend|frontend <registry> <sha>
set -euo pipefail
PART=$1 REGISTRY=$2 SHA=$3
ROOT=/opt/bepthaymao
SRC=$(cd "$(dirname "$0")" && pwd)
cd "$ROOT"

# Deploy backend và frontend có thể chạy cùng lúc (concurrency GitHub tách theo repo): khóa để chạy lần lượt.
exec 9>"$ROOT/.deploy.lock"
# Ngân sách: khóa 300s + pull ≤ 3×180s + migrate/up + ready 150s < timeout 1500s ở workflow, để không bị giết giữa migration.
flock -w 300 9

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
    apps="api worker"
    pulls="api worker migrate"
    checks='wget -qO- http://api:8080/health/ready' ;;
  frontend)
    set_image CUSTOMER_IMAGE "$REGISTRY/bepthaymao-customer:$SHA"
    set_image ADMIN_IMAGE "$REGISTRY/bepthaymao-admin:$SHA"
    apps="customer admin"
    pulls="customer admin"
    checks='wget -qO- http://customer:4000/healthz && wget -qO- http://admin:8080/healthz' ;;
  *) echo "Tham số đầu phải là backend hoặc frontend." >&2; exit 2 ;;
esac

dc() { local images=$1; shift; docker compose --env-file .env --env-file "$images" -f compose.yml "$@"; }

# Mỗi repo chỉ kéo và khởi động phần của mình cùng hạ tầng: backend không phụ thuộc image frontend và ngược lại.
infra="postgres redis rabbitmq traefik minio"

# Pull có thể treo vô hạn khi mạng VPS → registry chập chờn: giới hạn mỗi lần 3 phút, thử 3 lần.
# Pull đủ service sẽ chạy (hạ tầng + phần đang deploy) để `up` phía sau không tự pull mà không có giới hạn.
pulled=false
for attempt in 1 2 3; do
  # timeout không gọi được hàm shell dc, nên viết đủ lệnh.
  # shellcheck disable=SC2086
  if timeout 180 docker compose --env-file .env --env-file images.env.next -f compose.yml pull --quiet $infra $pulls; then
    pulled=true; break
  fi
  echo "Pull lần $attempt lỗi hoặc quá 3 phút, thử lại." >&2
  sleep 10
done
$pulled || { echo "Không pull được image sau 3 lần: kiểm tra mạng VPS tới registry." >&2; exit 1; }
dc images.env.next up -d --wait postgres redis rabbitmq traefik
# shellcheck disable=SC2086
dc images.env.next up -d $infra

if [ "$PART" = backend ]; then
  # Chỉ lùi image khi lỗi, không lùi migration (có thể mất dữ liệu).
  dc images.env.next run --rm migrate || { echo "Migration lỗi, không rollout." >&2; exit 1; }
fi

# shellcheck disable=SC2086
dc images.env.next up -d --no-deps $apps

# Image .NET chiseled không có shell/curl: kiểm sức khỏe từ container traefik (alpine, có wget).
ready() {
  for _ in $(seq 1 30); do
    if dc images.env.next exec -T traefik sh -c "$checks" >/dev/null 2>&1 \
      && { [ "$PART" != backend ] || [ "$(docker inspect -f '{{.State.Running}}' "$(dc images.env.next ps -q worker)")" = true ]; }; then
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
    # shellcheck disable=SC2086
    dc images.env up -d --no-deps $apps
    echo "Đã quay lại image trước." >&2
  fi
  exit 1
fi
