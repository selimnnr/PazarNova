#!/usr/bin/env bash
set -euo pipefail
base=http://127.0.0.1:5080
pay=http://127.0.0.1:5082
jar=$(mktemp)
trap 'rm -f "$jar"' EXIT
curl --retry 30 --retry-delay 2 --retry-all-errors -fsS "$base/health"
curl --retry 30 --retry-delay 2 --retry-all-errors -fsS "$pay/health"
post() {
  curl -fsS -b "$jar" -c "$jar" -H 'Content-Type: application/json' -H 'X-Kutuva: 1' -d "$2" "$base/api/$1"
}
id=$(cat /proc/sys/kernel/random/uuid)
post register "{\"email\":\"$id@example.com\",\"password\":\"Ab9.$id\",\"name\":\"Smoke Test\"}"
price=$(curl -fsS "$base/api/products" | jq '.[0].price')
order=$(post orders/ "{\"id\":\"$id\",\"items\":[{\"id\":1,\"quantity\":1,\"price\":$price}]}")
echo "$order" | jq -e '.total > 0 and (.checkoutUrl | length > 0)'
post "orders/$id/cancel" '{}' | jq -e '.cancelled'
curl -fsS "$base/sitemap.xml" | grep -q "urun=1"
curl -fsS "$base/feed.xml" | grep -q "<title>Kutuva</title>"
echo "PostgreSQL + Payments microservice smoke checks passed."
