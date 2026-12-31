# Removed with: Catalog
# shellcheck shell=bash

# The policy reads an address as the ConfigMap carries it, trimmed: an untrimmed port is a hop it blocks.
render_policy catalog "$OUT/port-padded.yaml" --set-string 'objectStore.endpoint=https://objects.example.com:9000 '
check 'a store address padded after its port opens that port' \
    test "$(egress_ports "$OUT/port-padded.yaml" "$(peer_pattern objectStore)")" = 9000
render_policy catalog "$OUT/port-padded.yaml" --set-string 'objectStore.endpoint= https://objects.example.com'
check 'a store address padded before its scheme opens its scheme port' \
    test "$(egress_ports "$OUT/port-padded.yaml" "$(peer_pattern objectStore)")" = 443

# The public base is the product service's alone (§10.8): stored there, and read by nothing in the BFF.
check 'catalog: ProductImages__Store__PublicBaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *ProductImages__Store__PublicBaseUrl: "https:\/\/images\.example\.com"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/catalog-object-store.yaml"

refuses_chart web-bff 'a public base on the BFF fails the render' \
    'objectStore.publicBaseUrl is set on a chart that' \
    --set-string 'objectStore.publicBaseUrl=https://images.example.invalid'
refuses_chart catalog 'a cleared public base fails the render' \
    'objectStore.publicBaseUrl is required' --set-string 'objectStore.publicBaseUrl='
refuses_chart catalog 'a plain-HTTP public base fails the render' \
    'HTTPS address this chart will accept' --set-string 'objectStore.publicBaseUrl=http://images.example.invalid'

refuses_chart catalog 'disabling redis the chart is configured for fails the render' \
    'redis.enabled is false' --set redis.enabled=false

refuses_chart catalog 'clearing the coordination Secret key fails the render' \
    'redis.secretRef.coordinationKey is required' --set-string 'redis.secretRef.coordinationKey='
# The two keys being present is not the same claim as their being different:
# a production overlay pointing both connections at the allkeys-lru instance
# renders green, and an evicted idempotency claim leaves no trace of having
# existed.
refuses_chart catalog 'pointing both Redis connections at one Secret key fails the render' \
    'are the same key' --set-string 'redis.secretRef.coordinationKey=cache-connection-string'
