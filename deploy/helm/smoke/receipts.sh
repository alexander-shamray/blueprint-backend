# Removed with: Receipts
# shellcheck shell=bash

# --------------------------------------------------------------------------
section 'The fiscal channel, the seller and the receipts window are required (ADR-053, ADR-357)'
# --------------------------------------------------------------------------
RECEIPTS="$OUT/receipts.yaml"
check 'receipts: the address is in the ConfigMap' \
    in_configmap "$RECEIPTS" '^ *Fiscal__BaseUrl: "https://fiscal.example.invalid/"$'
check 'receipts: the seller is in the ConfigMap' in_configmap "$RECEIPTS" '^ *Fiscal__SellerName: "Example"$'
check 'receipts: a tax id keeps its leading zeros' in_configmap "$RECEIPTS" '^ *Fiscal__SellerTaxId: "000000000"$'
check 'receipts: the window is in the ConfigMap' \
    in_configmap "$RECEIPTS" '^ *Jurisdiction__ReceiptRetention: "1021.00:00:00"$'
check 'receipts: an age nobody stated renders no key' outside_configmap "$RECEIPTS" 'Fiscal__GiveUpAge'
check 'receipts: Fiscal__ApiKey comes from a secretKeyRef, not a literal' \
    sh -c 'grep -A2 "^ *- name: Fiscal__ApiKey$" "$1" | grep -q "secretKeyRef:"' _ "$RECEIPTS"
check 'receipts: no ConfigMap carries Fiscal__ApiKey' outside_configmap "$RECEIPTS" 'Fiscal__ApiKey'
"$HELM" template receipts "$CHARTS_DIR/receipts" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for receipts) --set-string fiscal.giveUpAge=02:00:00 >"$OUT/receipts-age.yaml"
check 'receipts: a stated give-up age is in the ConfigMap' \
    in_configmap "$OUT/receipts-age.yaml" '^ *Fiscal__GiveUpAge: "02:00:00"$'

# ADR-363: a further channel beside the default, on a port of its own, and the two maps.
FISCAL_FURTHER='^ *Fiscal__(Channels|ByPaymentChannel|PaymentMeans)__'
check 'receipts: no further channel and no map renders no key' outside_configmap "$RECEIPTS" "$FISCAL_FURTHER"
FISCAL_CHANNELS='{"cash-office":{"baseUrl":"https://cash.example.invalid:8443/","apiKeySecretRef":{"name":"cash-fiscal","key":"api-key"}}}'
"$HELM" template receipts "$CHARTS_DIR/receipts" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for receipts) --set-json "fiscal.channels=$FISCAL_CHANNELS" \
    --set-string fiscal.byPaymentChannel.cash=cash-office --set-string fiscal.byPaymentChannel.card=default \
    --set-string fiscal.paymentMeans.cash=cash >"$OUT/receipts-channels.yaml"
for key in Channels ByPaymentChannel PaymentMeans; do
    printf '%s\n' 'kind: ConfigMap' "  Fiscal__${key}__a: \"b\"" >"$OUT/fiscal-further.yaml"
    check "the pattern for no further channel finds a Fiscal__$key row" \
        in_configmap "$OUT/fiscal-further.yaml" "$FISCAL_FURTHER"
done
check 'receipts: a further channel has its address in the ConfigMap' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__Channels__cash-office__BaseUrl: "https://cash.example.invalid:8443/"$'
check 'receipts: and its own key from a secretKeyRef' \
    secret_ref "$OUT/receipts-channels.yaml" Fiscal__Channels__cash-office__ApiKey
check 'receipts: the default keeps its key' secret_ref "$OUT/receipts-channels.yaml" Fiscal__ApiKey
check 'receipts: a payment channel is mapped to the further one' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__ByPaymentChannel__cash: "cash-office"$'
check 'receipts: and one to the default by name' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__ByPaymentChannel__card: "default"$'
check 'receipts: a means code is in the ConfigMap' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__PaymentMeans__cash: "cash"$'
render_policy receipts "$OUT/receipts-channels-policy.yaml" --set-json "fiscal.channels=$FISCAL_CHANNELS"
check 'receipts: the fence opens the port of every fiscal channel' \
    test "$(egress_ports "$OUT/receipts-channels-policy.yaml" "$(peer_pattern fiscal)")" = '443 8443'
refuses_chart receipts 'a further fiscal channel with no address fails the render' \
    'fiscal.channels.cash.baseUrl is required' \
    --set-json 'fiscal.channels={"cash":{"apiKeySecretRef":{"name":"s","key":"k"}}}'
refuses_chart receipts 'a further fiscal channel with no key reference fails the render' \
    'fiscal.channels.cash.apiKeySecretRef.name is required' \
    --set-json 'fiscal.channels={"cash":{"baseUrl":"https://cash.example.invalid/"}}'
refuses_chart receipts 'a further fiscal channel called default fails the render' 'the channel fiscal.baseUrl addresses' \
    --set-json 'fiscal.channels={"Default":{"baseUrl":"https://cash.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}'
refuses_chart receipts 'a fiscal channel name holding the configuration separator fails the render' \
    'fiscal.channels holds the name' \
    --set-json 'fiscal.channels={"a__b":{"baseUrl":"https://cash.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}'
refuses_chart receipts 'a payment channel mapped to no fiscal channel fails the render' \
    'which fiscal.channels does not hold' --set-string fiscal.byPaymentChannel.cash=cash-office
refuses_chart receipts 'a means that is no code fails the render' 'which is not a code of lower-case' \
    --set-string 'fiscal.paymentMeans.cash=Cash money'
refuses_chart receipts 'a map keyed by no payment channel name fails the render' 'which no payment channel this chart' \
    --set-string fiscal.paymentMeans.a__b=cash

refuses_chart receipts 'a cleared fiscal address fails the render' 'fiscal.baseUrl is required' \
    --set-string fiscal.baseUrl=
refuses_chart receipts 'a plain-HTTP fiscal address fails the render' 'not an HTTPS address this chart will accept' \
    --set-string fiscal.baseUrl=http://fiscal.example.invalid/
refuses_chart receipts 'a cleared seller name fails the render' 'fiscal.sellerName is required' \
    --set-string fiscal.sellerName=
refuses_chart receipts 'a cleared seller tax id fails the render' 'fiscal.sellerTaxId is required' \
    --set-string fiscal.sellerTaxId=
refuses_chart receipts 'a cleared fiscal key reference fails the render' 'fiscal.apiKeySecretRef.name is required' \
    --set-string fiscal.apiKeySecretRef.name=
refuses_chart receipts 'a give-up age that is not a TimeSpan fails the render' 'not a TimeSpan this chart will accept' \
    --set-string 'fiscal.giveUpAge=1 day'
refuses_chart receipts 'a fiscal setting with the capability off fails the render' 'but a fiscal setting is set' \
    --set fiscal.enabled=false
refuses_chart receipts 'the fiscal capability off and cleared fails the render' \
    'fiscal.enabled is false on the receipts chart' --set fiscal.enabled=false --set-string fiscal.baseUrl= \
    --set-string fiscal.sellerName= --set-string fiscal.sellerTaxId= --set fiscal.apiKeySecretRef=null
refuses_chart receipts 'a cleared receipts window fails the render' 'jurisdiction.receiptRetention is required' \
    --set-string jurisdiction.receiptRetention=
refuses_chart receipts 'a receipts window that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'jurisdiction.receiptRetention=5 years'
refuses_chart receipts 'the receipts jurisdiction off and cleared fails the render' \
    'jurisdiction.enabled is false on the receipts chart' --set jurisdiction.enabled=false \
    --set-string jurisdiction.receiptRetention=
refuses_removed receipts jurisdiction.receiptRetention \
    'jurisdiction.receiptRetention is required on the receipts chart'
# Not through the overlay, whose --set-string would win over the number a values file holds.
printf 'fiscal: { baseUrl: "https://fiscal.example.invalid/", sellerName: Example, sellerTaxId: 012345 }\n' \
    >"$OUT/receipts-number.values.yaml"
if "$HELM" template receipts "$CHARTS_DIR/receipts" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    --set-string jurisdiction.receiptRetention=1021.00:00:00 --values "$OUT/receipts-number.values.yaml" \
    >"$OUT/receipts-number.txt" 2>&1; then
    fail 'an unquoted tax id fails the render — it rendered instead'
else
    check 'an unquoted tax id fails the render' grep -q 'fiscal.sellerTaxId is not a string' "$OUT/receipts-number.txt"
fi

for map in byPaymentChannel paymentMeans; do
    refuses_chart receipts "fiscal.$map with two names apart only in case fails the render" \
        "fiscal.$map holds .* differs from it only in case" \
        --set-string "fiscal.$map.cash=default" --set-string "fiscal.$map.Cash=default"
done

reaches_by_port receipts fiscal 443

judge_capability fiscal fiscal.enabled \
    --set fiscal.enabled=true \
    --set-string fiscal.baseUrl=https://fiscal.example.invalid/ \
    --set-string fiscal.sellerName=Example --set-string fiscal.sellerTaxId=000000000 \
    --set-string fiscal.apiKeySecretRef.name=the-fiscal-channel \
    --set-string fiscal.apiKeySecretRef.key=api-key
