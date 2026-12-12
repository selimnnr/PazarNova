#!/usr/bin/env bash
set -euo pipefail
base=http://127.0.0.1:5080
jar=$(mktemp)
trap 'rm -f "$jar"' EXIT
curl --retry 30 --retry-delay 2 --retry-all-errors -fsS "$base/health"
post() {
  curl -fsS -b "$jar" -c "$jar" -H 'Content-Type: application/json' -H 'X-PazarNova: 1' -d "$2" "$base/api/$1"
}
id=$(cat /proc/sys/kernel/random/uuid)
post register "{\"email\":\"$id@example.com\",\"password\":\"Ab9.$id\"}"
price=$(curl -fsS "$base/api/products" | jq '.[0].price')
post orders/ "{\"id\":\"$id\",\"items\":[{\"id\":1,\"quantity\":1,\"price\":$price}]}" | jq -e '.total > 0'
post "orders/$id/cancel" '{}' | jq -e '.cancelled'
for attempt in {1..45}; do
  summary=$(docker compose exec -T clickhouse sh -c 'clickhouse-client --user reports --password "$CLICKHOUSE_PASSWORD" --query "$1"' sh "SELECT uniqExact(eventId), sum(kurus) FROM order_events WHERE orderId='$id'" || true)
  if [[ "$summary" == $'2\t0' ]]; then
    docker compose exec -T cache redis-cli EXISTS pazarnova:catalog:v1 | grep -q 1
    docker compose exec -T search curl -fsS http://localhost:9200/pazarnova/_count | jq -e '.count == 12'
    echo "Order and cancellation received."
    exit 0
  fi
  sleep 3
done
echo "Timed out waiting for the two events"
exit 1
