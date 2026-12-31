# Removed with: Payments
# shellcheck shell=bash

# --------------------------------------------------------------------------
section 'paymentProvider is a capability, and its address is required'
# --------------------------------------------------------------------------
# Both keys are read eagerly by AddPaymentChannels, so every state below that
# renders cleanly is a pod that will not start. Asserted in both directions:
# supplied, the two keys land in the right Kind; absent or contradicted, the
# render is refused rather than deferred to the cluster.
PAYMENTS_RENDER=$("$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/)
printf '%s\n' "$PAYMENTS_RENDER" >"$OUT/payments-capability.yaml"
# Both keys are asserted by PLACEMENT and not by presence, because §15.4 puts
# them in different Kinds and a global grep proves neither: the address would
# satisfy one that moved it into the pod environment, and the credential would
# satisfy one that rendered it as a literal. A gate watching only the name
# stops covering the thing it was added for the moment the value moves.
check 'payments: Payments__Channels__default__BaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Payments__Channels__default__BaseUrl: "https:\/\/psp\.example\.invalid\/"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/payments-capability.yaml"
check 'payments: Payments__DefaultChannel names the channel the two keys configure'     awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Payments__DefaultChannel: "default"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/payments-capability.yaml"
check 'payments: Payments__Channels__default__ApiKey comes from a secretKeyRef, not a literal' \
    awk '/^ *- name: Payments__Channels__default__ApiKey$/ { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/payments-capability.yaml"
check 'payments: no ConfigMap carries Payments__Channels__default__ApiKey' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /Payments__Channels__default__ApiKey/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/payments-capability.yaml"
# ADR-241's notification secrets are optional references: a channel that sends
# no notification states none, and the host then refuses every delivery. Each
# is asserted by placement as the key above is, and by absence when unstated.
check 'payments: with no notification secret stated, none is rendered' \
    test "$(count 'NotificationSecret' "$OUT/payments-capability.yaml")" = 0
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-string paymentProvider.notificationSecretRef.name=payments-provider \
    --set-string paymentProvider.notificationSecretRef.key=notification-secret \
    >"$OUT/payments-notification.yaml"
check 'payments: the notification secret comes from a secretKeyRef' \
    secret_ref "$OUT/payments-notification.yaml" Payments__Channels__default__NotificationSecret
check 'payments: the previous secret is not rendered until it is stated' \
    test "$(count 'NotificationSecretPrevious' "$OUT/payments-notification.yaml")" = 0
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-string paymentProvider.notificationSecretRef.name=payments-provider \
    --set-string paymentProvider.notificationSecretRef.key=notification-secret \
    --set-string paymentProvider.notificationSecretPreviousRef.name=payments-provider \
    --set-string paymentProvider.notificationSecretPreviousRef.key=notification-secret-previous \
    >"$OUT/payments-rotation.yaml"
check 'payments: mid-rotation, the previous secret comes from a secretKeyRef too' \
    secret_ref "$OUT/payments-rotation.yaml" Payments__Channels__default__NotificationSecretPrevious
check 'payments: mid-rotation, the current secret is still rendered' \
    secret_ref "$OUT/payments-rotation.yaml" Payments__Channels__default__NotificationSecret
check 'payments: no ConfigMap carries a notification secret' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /NotificationSecret/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/payments-rotation.yaml"
# The map: every channel is rendered under its own name, and the flat keys are
# refused beside it rather than guessed at. The set is two channels on two
# ports, the first with every optional key and the second with none.
CHANNELS='{"card":{"baseUrl":"https://psp.example.invalid/","apiKeySecretRef":{"name":"card-psp","key":"api-key"},"notificationSecretRef":{"name":"card-psp","key":"notification-secret"},"returnUrl":"https://shop.example.invalid/back","description":"Card","locale":"en"},"wallet":{"baseUrl":"https://wallet.example.invalid:8443/","apiKeySecretRef":{"name":"wallet-psp","key":"api-key"}}}'
render_policy payments "$OUT/payments-channels-policy.yaml" \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card \
    >"$OUT/payments-channels.yaml"
check 'payments: Payments__DefaultChannel names the channel the map chose' \
    in_configmap "$OUT/payments-channels.yaml" '^ *Payments__DefaultChannel: "card"$'
check 'payments: each channel in the map has its address in the ConfigMap' \
    test "$(grep -c 'Payments__Channels__\(card\|wallet\)__BaseUrl: "https://' "$OUT/payments-channels.yaml")" = 2
check 'payments: ReturnUrl, Description and Locale are in the ConfigMap under their channel' \
    test "$(grep -c 'Payments__Channels__card__\(ReturnUrl\|Description\|Locale\): "' "$OUT/payments-channels.yaml")" = 3
check 'payments: a channel that states no optional key renders none' \
    test "$(count 'Payments__Channels__wallet__\(ReturnUrl\|Description\|Locale\)' "$OUT/payments-channels.yaml")" = 0
check 'payments: each channel has its own key from a secretKeyRef' \
    bash -c "$(declare -f secret_ref); secret_ref \"$OUT/payments-channels.yaml\" Payments__Channels__card__ApiKey && secret_ref \"$OUT/payments-channels.yaml\" Payments__Channels__wallet__ApiKey"
check 'payments: the notification secret is rendered for the channel that states it' \
    secret_ref "$OUT/payments-channels.yaml" Payments__Channels__card__NotificationSecret
check 'payments: and for no other' \
    test "$(count 'Payments__Channels__wallet__NotificationSecret' "$OUT/payments-channels.yaml")" = 0
check 'payments: the map renders no channel named default' \
    test "$(count 'Payments__Channels__default__' "$OUT/payments-channels.yaml")" = 0
check 'payments: the fence opens the port of every channel' \
    test "$(egress_ports "$OUT/payments-channels-policy.yaml" "$(peer_pattern paymentProvider)")" = '443 8443'
# ADR-125: the rollout holds the two releases to one map, so the worker's chart
# must render it as the API's does, every key and every reference.
"$HELM" template payments-worker "$CHARTS_DIR/payments-worker" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.defaultChannel=card \
    >"$OUT/payments-worker-channels.yaml"
payment_settings() { grep -A4 '^ *\(- name: \)\{0,1\}Payments__' "$1" | grep 'Payments__\|psp"\|key: '; }
check 'payments-worker: the map renders the settings and references the payments chart renders' \
    test "$(payment_settings "$OUT/payments-worker-channels.yaml")" = "$(payment_settings "$OUT/payments-channels.yaml")"
check 'payments-worker: and that comparison reads both channels, keys included' \
    test "$(payment_settings "$OUT/payments-worker-channels.yaml" | grep -c 'BaseUrl\|ApiKey')" = 4
refuses_chart payments 'payments: the map beside the flat address is refused' \
    'paymentProvider.channels is stated beside' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/
refuses_chart payments 'payments: the map with no default channel is refused' \
    'paymentProvider.defaultChannel is required' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl=
refuses_chart payments 'payments: a default channel the map does not hold is refused' \
    'which paymentProvider.channels does not hold' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=cheque
refuses_chart payments 'payments: a default channel with no map is refused' \
    'paymentProvider.defaultChannel is stated with no paymentProvider.channels' \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ --set-string paymentProvider.defaultChannel=card
refuses_chart payments 'payments: a channel name holding the configuration separator is refused' \
    'which the host or its configuration keys would refuse' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"a__b":{"baseUrl":"https://psp.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=a__b
refuses_chart payments 'payments: two channel names that differ only in case are refused' \
    'differs from it only in case' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"card":{"baseUrl":"https://a.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}},"Card":{"baseUrl":"https://b.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=card
refuses_chart payments 'payments: a channel with no address is refused' \
    'paymentProvider.channels.card.baseUrl is required' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"card":{"apiKeySecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=card
refuses_chart payments 'payments: a channel with no key reference is refused' \
    'paymentProvider.channels.card.apiKeySecretRef.name is required' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"card":{"baseUrl":"https://psp.example.invalid/"}}' \
    --set-string paymentProvider.defaultChannel=card
# ADR-271: a channel collected on delivery is its kind and its notification
# secret. It dials nobody, so beside the two above it opens no port, and alone
# it leaves the fence with no provider rule at all.
ON_DELIVERY='{"kind":"on-delivery","notificationSecretRef":{"name":"cash","key":"notification-secret"}}'
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-json "paymentProvider.channels=${CHANNELS%\}},\"cash\":$ON_DELIVERY}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=cash >"$OUT/payments-on-delivery.yaml"
check 'payments: a channel collected on delivery has its kind in the ConfigMap' \
    in_configmap "$OUT/payments-on-delivery.yaml" '^ *Payments__Channels__cash__Kind: "on-delivery"$'
check 'payments: and its notification secret from a secretKeyRef' \
    secret_ref "$OUT/payments-on-delivery.yaml" Payments__Channels__cash__NotificationSecret
check 'payments: and neither an address nor a key' \
    test "$(count 'Payments__Channels__cash__\(BaseUrl\|ApiKey\)' "$OUT/payments-on-delivery.yaml")" = 0
check 'payments: a channel with a provider renders no kind' \
    test "$(count 'Payments__Channels__\(card\|wallet\)__Kind' "$OUT/payments-on-delivery.yaml")" = 0
# ADR-435: a channel kept for its open payments alone is still rendered whole,
# beside a setting only a channel that states it carries.
RETIRING="${CHANNELS%\}\}},\"offered\":false}}"
renders_retiring() {
    local chart="$1"
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
        --set-json "paymentProvider.channels=$RETIRING" --set-string paymentProvider.baseUrl= \
        --set-string paymentProvider.defaultChannel=card >"$OUT/$chart-retiring.yaml"
    check "$chart: a channel that is not offered says so in the ConfigMap" \
        in_configmap "$OUT/$chart-retiring.yaml" '^ *Payments__Channels__wallet__Offered: "false"$'
    check "$chart: and keeps its address" \
        in_configmap "$OUT/$chart-retiring.yaml" '^ *Payments__Channels__wallet__BaseUrl: "https://'
    check "$chart: a channel that states nothing of it renders nothing of it" \
        test "$(count 'Payments__Channels__card__Offered' "$OUT/$chart-retiring.yaml")" = 0
}
renders_retiring payments
renders_retiring payments-worker
refuses_chart payments 'payments: a default channel that is not offered is refused' \
    'paymentProvider.channels.wallet.offered is false' \
    --set-json "paymentProvider.channels=$RETIRING" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=wallet
refuses_chart payments 'payments: an offered setting that is no boolean is refused' \
    'paymentProvider.channels.wallet.offered is no,' \
    --set-json "paymentProvider.channels=${RETIRING/false/\"no\"}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=card
render_policy payments "$OUT/payments-on-delivery-beside.yaml" \
    --set-json "paymentProvider.channels=${CHANNELS%\}},\"cash\":$ON_DELIVERY}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=cash
check 'payments: the fence opens the ports of the channels that dial and no other' \
    test "$(egress_ports "$OUT/payments-on-delivery-beside.yaml" "$(peer_pattern paymentProvider)")" = '443 8443'
render_policy payments "$OUT/payments-on-delivery-alone.yaml" \
    --set-json "paymentProvider.channels={\"cash\":$ON_DELIVERY}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=cash
check 'payments: a host whose one channel is collected on delivery opens no provider port' \
    test -z "$(egress_ports "$OUT/payments-on-delivery-alone.yaml" "$(peer_pattern paymentProvider)")"
refuses_chart payments 'payments: a kind that is not on-delivery is refused' \
    'paymentProvider.channels.cash.kind is not' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"cash":{"kind":"courier","notificationSecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=cash
refuses_chart payments 'payments: an address on a channel collected on delivery is refused' \
    'paymentProvider.channels.cash.baseUrl is stated' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"cash":{"kind":"on-delivery","baseUrl":"https://psp.example.invalid/","notificationSecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=cash
refuses_chart payments 'payments: a channel collected on delivery with no notification secret is refused' \
    'paymentProvider.channels.cash.notificationSecretRef is required' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"cash":{"kind":"on-delivery"}}' \
    --set-string paymentProvider.defaultChannel=cash
refuses_chart web-bff 'a channel map with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl=
# ADR-241: what delivers a channel's notifications is not the gateway, so the
# deployment names it beside the gateway and the fence admits both by name.
render_policy payments "$OUT/payments-ingress.yaml" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-json 'networkPolicy.ingressFrom=[{"workload":"gateway","port":"http"},{"workload":"psp-connector","port":"http"}]'
check 'payments: a second ingress workload is admitted beside the gateway' \
    test "$(grep -c 'app.kubernetes.io/name: \(gateway\|psp-connector\)$' "$OUT/payments-ingress.yaml")" = 2
refuses_chart web-bff 'a notification secret reference with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set paymentProvider.notificationSecretRef.name=psp --set paymentProvider.notificationSecretRef.key=key
if "$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" >/dev/null 2>&1; then
    fail 'payments: rendered with no paymentProvider.baseUrl; a deploy that forgot it must fail here, not at start'
fi
# Two guards, and each is held by its own message so that neither can stand in for the other. The library's
# coherence guard refuses a setting while the capability is off, and is the only refusal on every chart but
# payments, which renders it first; capabilities.yaml refuses the switch itself, whatever else is set, once
# nothing is left set for the library to refuse.
refuses_chart payments 'payments: an address with the capability off is refused by the library guard' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set paymentProvider.enabled=false --set paymentProvider.apiKeySecretRef=null \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/
refuses_chart payments 'payments: the capability off and cleared is refused by the chart' \
    'paymentProvider.enabled is false on the payments chart' \
    --set paymentProvider.enabled=false --set paymentProvider.apiKeySecretRef=null \
    --set-string paymentProvider.baseUrl=
refuses_chart web-bff 'a paymentProvider address with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/
refuses_chart web-bff 'a paymentProvider key reference with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set paymentProvider.apiKeySecretRef.name=psp-key --set paymentProvider.apiKeySecretRef.key=key

if [ -n "$UNJUDGED_CHARTS" ]; then
    pass "the unjudged class is read from the descriptors ($UNJUDGED_CHARTS)"
else
    fail 'no chart is classified unjudged, so the sections that ask it of one ask nothing'
fi

# The same guard on the other key it protects, which needs the payments chart
# rather than the gateway: `refuses` renders the gateway, which has no
# capability to carry an address at all.
refuses_payments() {
    local label="$1" needle="$2"
    shift 2
    if "$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        "$@" >"$OUT/payments-bad-url.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/payments-bad-url.txt"
    fi
}

for bad in 'psp.example.invalid' 'ftp://psp.example.invalid/' \
    'http://psp.example.invalid/' 'https://user:key@psp.example.invalid/' \
    'https://psp.example.invalid/?x' 'https://psp.example.invalid/#f' \
    'https://:443/' 'https://psp.example.invalid:bad/' \
    'https://[::1/' 'https://*.psp.example.invalid/'; do
    refuses_payments "a provider address of '$bad' fails the render" \
        'HTTPS address this chart will accept' \
        --set-string "paymentProvider.baseUrl=$bad"
done

for bad in 'https://psp.example.invalid:65536/' 'https://psp.example.invalid:0/'; do
    refuses_payments "a provider address on port '${bad%/}' fails the render" \
        'outside 1-65535' \
        --set-string "paymentProvider.baseUrl=$bad"
done

# And the other direction, because a guard that only ever refuses is
# indistinguishable from one that refuses everything: the shapes an operator
# legitimately writes must still render.
for good in 'https://psp.example.invalid/' 'https://psp.example.invalid:8443/v1/' \
    'https://psp.example.invalid'; do
    check "a provider address of '$good' renders" \
        "$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        --set-string "paymentProvider.baseUrl=$good"
done

refuses_chart payments 'an unquoted locale on the flat channel fails the render' \
    'paymentProvider.locale is false, which YAML reads as a bool' --set paymentProvider.locale=false
refuses_chart payments 'an unquoted locale in the map fails the render' \
    'paymentProvider.channels.card.locale is false, which YAML reads as a bool' \
    --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card --set-json \
    'paymentProvider.channels={"card":{"baseUrl":"https://psp.example.invalid/","apiKeySecretRef":{"name":"a","key":"b"},"locale":false}}'
refuses_chart payments 'a flat locale beside the map fails the render' 'a flat returnUrl, description or locale' \
    --set-string paymentProvider.baseUrl= --set-string paymentProvider.locale=en --set-json 'paymentProvider.channels={"card":{}}'
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string "image.tag=$TAG" $(overlay_for payments) \
    --set-string paymentProvider.returnUrl=https://shop.example.invalid/return --set-string paymentProvider.locale=en \
    --set-string paymentProvider.description=Order >"$OUT/payments-flat-texts.yaml"
for row in 'ReturnUrl: "https://shop.example.invalid/return"' 'Description: "Order"' 'Locale: "en"'; do
    check "the flat channel renders ${row%%:*}" \
        in_configmap "$OUT/payments-flat-texts.yaml" "^ *Payments__Channels__default__$row\$"
done

check 'a row an amending record adds is read: the payments-worker chart is classed' \
    test "$(adr104_says payments-worker)" = Yes
check 'and the row ADR-104 gives a service still holds where no later record restates it' \
    test "$(adr104_says payments)" = No

refuses_own "a permission entry of 'Payments:Admin' fails the render" 'another policy already holds' \
    --set-json 'routePermissions=["partner:read","Payments:Admin"]'

reaches_by_port payments paymentProvider 443

reaches_by_port payments-worker paymentProvider 443

judge_capability paymentProvider paymentProvider.enabled \
    --set paymentProvider.enabled=true \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-string paymentProvider.apiKeySecretRef.name=psp \
    --set-string paymentProvider.apiKeySecretRef.key=api-key
