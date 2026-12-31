# Removed with: Shipping
# shellcheck shell=bash

# --------------------------------------------------------------------------
section "Shipping's chart declares its capabilities, and each is required"
# --------------------------------------------------------------------------
# Shipping's host reads every key below before it will start (§15.4), so each state that renders cleanly here is a pod
# that never starts. Asserted by placement: §15.4 puts the credential in a Secret and the rest in Config, and a global
# grep proves neither.
SHIPPING_RENDER=$("$HELM" template shipping "$CHARTS_DIR/shipping" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" $(overlay_for shipping))
printf '%s\n' "$SHIPPING_RENDER" >"$OUT/shipping-capability.yaml"

check 'shipping: Carrier__BaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Carrier__BaseUrl: "https:\/\/carrier\.example\.invalid\/"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: AddressSource__BaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *AddressSource__BaseUrl: / { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: both jurisdiction windows are in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Jurisdiction__[A-Za-z]+Retention: / { n++ }
         END { exit n == 2 ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: the give-up age is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Fulfilment__GiveUpAge: "3\.00:00:00"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: Carrier__ApiKey comes from a secretKeyRef, not a literal' \
    awk '/^ *- name: Carrier__ApiKey$/ { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: no ConfigMap carries Carrier__ApiKey' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /Carrier__ApiKey/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/shipping-capability.yaml"

refuses_chart shipping 'a cleared carrier address fails the render' \
    'carrier.baseUrl is required' --set-string 'carrier.baseUrl='
refuses_chart shipping 'a plain-HTTP carrier address fails the render' \
    'HTTPS address this chart will accept' \
    --set-string 'carrier.baseUrl=http://carrier.example.invalid/'
refuses_chart shipping 'a carrier setting with the capability off fails the render' \
    'but a carrier setting is set' --set carrier.enabled=false
refuses_chart shipping 'the carrier capability off and cleared fails the render' \
    'carrier.enabled is false on the shipping chart' \
    --set carrier.enabled=false --set carrier.apiKeySecretRef=null \
    --set-string 'carrier.baseUrl='
refuses_chart shipping 'a cleared address source fails the render' \
    'addressSource.baseUrl is required' --set-string 'addressSource.baseUrl='
refuses_chart shipping 'an address source that is not an address fails the render' \
    'not an address this chart will accept' --set-string 'addressSource.baseUrl=ordering-api:8081'
refuses_chart shipping 'an address source carrying credentials fails the render' \
    'not an address this chart will accept' \
    --set-string 'addressSource.baseUrl=http://u:p@ordering-api:8081'
refuses_chart shipping 'an address source with a wildcard host fails the render' \
    'not an address this chart will accept' --set-string 'addressSource.baseUrl=http://*.ordering:8081'
refuses_chart shipping 'an address source on a port past 65535 fails the render' \
    'outside 1-65535' --set-string 'addressSource.baseUrl=http://ordering-api:80810'
refuses_chart shipping 'an address source with the capability off fails the render' \
    'but addressSource.baseUrl is set' --set addressSource.enabled=false
refuses_chart shipping 'the address source off and cleared fails the render' \
    'addressSource.enabled is false on the shipping chart' \
    --set addressSource.enabled=false --set-string 'addressSource.baseUrl='
refuses_chart shipping 'a cleared retention window fails the render' \
    'jurisdiction.addressRetention is required' \
    --set-string 'jurisdiction.addressRetention='
refuses_chart shipping 'a retention window that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' \
    --set-string 'jurisdiction.trackingRetention=90 days'
refuses_chart shipping 'a retention window counted in hours past 23 fails the render' \
    'not a TimeSpan this chart will accept' \
    --set-string 'jurisdiction.addressRetention=72:00:00'
refuses_chart shipping 'a jurisdiction the capability is off for fails the render' \
    'but a jurisdiction setting is set' --set jurisdiction.enabled=false
refuses_chart shipping 'the jurisdiction off and cleared fails the render' \
    'jurisdiction.enabled is false on the shipping chart' \
    --set jurisdiction.enabled=false --set-string 'jurisdiction.addressRetention=' \
    --set-string 'jurisdiction.trackingRetention='
refuses_removed shipping jurisdiction.trackingRetention \
    'jurisdiction.trackingRetention is required on the shipping chart'
refuses_chart shipping 'client credentials off with a client id fails the render' \
    'identity.clientCredentials is false but identity.clientId is set' \
    --set identity.clientCredentials=false
refuses_chart shipping 'client credentials off and cleared fails the render' \
    'identity.clientCredentials is false on the shipping chart' \
    --set identity.clientCredentials=false --set-string 'identity.clientId='
refuses_chart shipping 'a cleared give-up age fails the render' \
    'fulfilment.giveUpAge is required' --set-string 'fulfilment.giveUpAge='
refuses_chart shipping 'a give-up age that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'fulfilment.giveUpAge=3 days'
refuses_chart shipping 'a give-up age with the capability off fails the render' \
    'but fulfilment.giveUpAge is set' --set fulfilment.enabled=false
refuses_chart shipping 'the give-up age off and cleared fails the render' \
    'fulfilment.enabled is false on the shipping chart' \
    --set fulfilment.enabled=false --set-string 'fulfilment.giveUpAge='
check 'a retention window in days-and-time form still renders' \
    "$HELM" template shipping "$CHARTS_DIR/shipping" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for shipping) --set-string 'jurisdiction.addressRetention=1.12:30'

worker_shape shipping

# Aimed at a chart with no Service, where a message naming one would be false.
refuses_chart shipping 'the workload-name message holds on a chart with no Service' \
    'the Service included where there is one' --set-string 'workload.name= '

refuses_own 'a cluster under an id ADR-104 lets an operator stop fails the render' 'clusters.shipping is an id the platform' \
    --set clusters.shipping.address=http://elsewhere:8080/

reaches_by_port shipping carrier 443

judge_capability carrier carrier.enabled \
    --set carrier.enabled=true \
    --set-string carrier.baseUrl=https://carrier.example.invalid/ \
    --set-string carrier.apiKeySecretRef.name=the-carrier \
    --set-string carrier.apiKeySecretRef.key=api-key
