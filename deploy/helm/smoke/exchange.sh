# Removed with: Exchange
# shellcheck shell=bash

# --------------------------------------------------------------------------
section 'An ERP is exchanged with where the deployment names one, and otherwise nothing is (ADR-368, ADR-370)'
# --------------------------------------------------------------------------
EXCHANGE="$OUT/exchange.yaml"
check 'exchange: an ERP renders the mode that calls it' in_configmap "$EXCHANGE" '^ *Exchange__Mode: "Http"$'
check 'exchange: its address is in the ConfigMap' \
    in_configmap "$EXCHANGE" '^ *Exchange__BaseUrl: "https://erp.example.invalid/"$'
check 'exchange: so is the seller' \
    in_configmap "$EXCHANGE" '^ *Exchange__Seller: "0199e0a0-0000-7000-8000-000000000001"$'
check "exchange: the ERP's key is a Secret reference" secret_ref "$EXCHANGE" Exchange__ApiKey
check "exchange: no ConfigMap carries the ERP's key" outside_configmap "$EXCHANGE" 'Exchange__ApiKey'

"$HELM" template exchange "$CHARTS_DIR/exchange" $NETPOL_OVERLAY --set-string "image.tag=$TAG" >"$OUT/exchange-off.yaml"
check 'exchange: the chart as shipped renders no exchange key, no grant and neither Secret' \
    test "$(count 'Exchange__\|Identity__Client__\|exchange-erp\|exchange-identity' "$OUT/exchange-off.yaml")" -eq 0
check 'exchange: the chart as shipped still renders its workload' \
    test "$(count '^kind: Deployment$' "$OUT/exchange-off.yaml")" -eq 1
policy_of "$OUT/exchange-off.yaml" >"$OUT/exchange-off.policy.yaml"
check 'exchange: the chart as shipped opens no egress to an ERP' \
    test "$(count "cidr: $(cidr_of erp)$" "$OUT/exchange-off.policy.yaml")" -eq 0

refuses_chart exchange 'a plain-HTTP ERP fails the render' 'not an HTTPS address this chart will accept' \
    --set-string erp.baseUrl=http://erp.example.invalid/
refuses_chart exchange 'an ERP with no seller fails the render' 'erp.seller is required' --set-string erp.seller=
refuses_chart exchange 'a seller that is no id fails the render' "not a seller's id" --set-string erp.seller=shop
refuses_chart exchange 'the empty id as the seller fails the render' "not a seller's id" \
    --set-string erp.seller=00000000-0000-0000-0000-000000000000
refuses_chart exchange 'a seller with no ERP fails the render' 'erp.seller is set and erp.baseUrl is empty' \
    --set-string erp.baseUrl=
refuses_chart exchange 'an ERP with no key reference fails the render' 'erp.apiKeySecretRef.name is required' \
    --set erp.apiKeySecretRef=null
refuses_chart exchange 'an ERP with no address for Catalog fails the render' 'erp.catalogBaseUrl is required' \
    --set-string erp.catalogBaseUrl=
refuses_chart exchange 'an ERP with an address for Inventory that is none fails the render' \
    'erp.inventoryBaseUrl is not an address this chart will accept' --set-string erp.inventoryBaseUrl=inventory-api:8080
refuses_chart exchange 'an ERP with no egress peer stated fails the render' 'networkPolicy.erp.to is required' \
    --set networkPolicy.erp.to=null
refuses_chart exchange 'an ERP with the grant off and cleared fails the render' \
    'identity.clientCredentials is false on the exchange chart' \
    --set identity.clientCredentials=false --set-string identity.clientId=
refuses_foreign web-bff 'an ERP is refused on a chart that is not Exchange' 'erp is set on the web-bff chart' \
    --set-string erp.apiKeySecretRef.name=exchange-erp

check "Exchange's two peers are in its render, for the name gate to have read" \
    test "$(grep -cE '^ *Exchange__(Catalog|Inventory)__BaseUrl: "http://' "$OUT/exchange.yaml")" -eq 2

reaches_by_port exchange erp 443
