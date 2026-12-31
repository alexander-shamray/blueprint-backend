# Removed with: Notifications
# shellcheck shell=bash

# --------------------------------------------------------------------------
section "Notifications' chart declares its capabilities, and each is required"
# --------------------------------------------------------------------------
# The worker reads every key below before it will start (§15.4), so each state
# that renders cleanly here is a pod that never starts. Asserted by placement:
# §15.4 puts the relay's password in a Secret and every other key in Config.
N="$OUT/notifications-capability.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" $(overlay_for notifications) >"$N"

check 'notifications: the relay host is in the ConfigMap' in_configmap "$N" '^ *Mail__Host: "relay[.]example[.]invalid"$'
check 'notifications: the submission port is in the ConfigMap' in_configmap "$N" '^ *Mail__Port: "587"$'
check 'notifications: the sender is in the ConfigMap' \
    in_configmap "$N" '^ *Mail__From: "no-reply@commerce[.]example[.]invalid"$'
check 'notifications: StartTls is in the ConfigMap' in_configmap "$N" '^ *Mail__Security: "StartTls"$'
check 'notifications: the relay user is in the ConfigMap' in_configmap "$N" '^ *Mail__UserName: "notifications"$'
check 'notifications: Mail__Password comes from a secretKeyRef, not a literal' \
    awk '/^ *- name: Mail__Password$/ { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$N"
check 'notifications: no ConfigMap carries Mail__Password' outside_configmap "$N" 'Mail__Password'
check 'notifications: the contact source is in the ConfigMap' \
    in_configmap "$N" '^ *ContactSource__BaseUrl: "https://id[.]example[.]invalid/"$'
check 'notifications: its realm is in the ConfigMap' in_configmap "$N" '^ *ContactSource__Realm: "commerce"$'
check 'notifications: the language set is in the ConfigMap' in_configmap "$N" '^ *Jurisdiction__Languages__0: "en"$'
check 'notifications: the zone is in the ConfigMap' in_configmap "$N" '^ *Jurisdiction__TimeZone: "Europe/London"$'
check 'notifications: its four windows are in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Jurisdiction__[A-Za-z]+Retention: / { n++ }
         END { exit n == 4 ? 0 : 1 }' "$N"
check 'notifications: the required pair is in the ConfigMap' \
    in_configmap "$N" '^ *Jurisdiction__Required__0: "order-placed/email"$'
check 'notifications: two required pairs render two indexed keys, in order' \
    sh -c '"$0" template notifications "$1" --set-string "image.tag=$2" $3 \
        --set-string "jurisdiction.required={order-placed/email,shipment-delivered/push}" |
        grep -q "Jurisdiction__Required__1: \"shipment-delivered/push\""' \
    "$HELM" "$CHARTS_DIR/notifications" "$TAG" "$(overlay_for notifications) $NETPOL_OVERLAY"
# From a values file, since --set's {} is a list of one empty string; and without the overlay's pair, which would
# override it.
printf 'jurisdiction:\n  required: []\n' >"$OUT/none-required-values.yaml"
if "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(field notifications overlay | awk 'index($0, "jurisdiction.required=") != 1' |
        sed 's/^/--set-string /' | tr '\n' ' ') -f "$OUT/none-required-values.yaml" >"$OUT/none-required.txt" 2>&1; then
    check 'notifications: a stated none renders no required pair' \
        sh -c '! grep -q "Jurisdiction__Required__" "$0"' "$OUT/none-required.txt"
else
    fail 'notifications: a stated none fails the render — it must render, with no required pair'
fi
check 'notifications: the give-up age is in the ConfigMap' in_configmap "$N" '^ *Delivery__GiveUpAge: "1[.]00:00:00"$'
check "notifications: the token is asked for under ADR-052's roles scope" \
    in_configmap "$N" '^ *Identity__Client__Scope: "roles"$'
check 'notifications: three languages render three indexed keys, in order' \
    sh -c '"$0" template notifications "$1" --set-string "image.tag=$2" $3 \
        --set-string "jurisdiction.languages={en,kk,ru}" | grep -q "Jurisdiction__Languages__2: \"ru\""' \
    "$HELM" "$CHARTS_DIR/notifications" "$TAG" "$(overlay_for notifications) $NETPOL_OVERLAY"
check 'notifications: a sender with a display name renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from=Commerce <no-reply@commerce.example.invalid>'
check 'notifications: a quoted display name holding a comma renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from="Commerce\, Inc." <no-reply@commerce.example.invalid>'
check 'notifications: a display name with an escaped quote renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from="Commerce \\"Shop\\"" <no-reply@commerce.example.invalid>'
check 'notifications: a display name quoted after a word renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from=Commerce "Shop\, Ltd" <no-reply@commerce.example.invalid>'

refuses_chart notifications 'a cleared relay host fails the render' \
    'mail.host is required' --set-string 'mail.host='
refuses_chart notifications 'a relay host written as an address fails the render' \
    'not a host name this chart will accept' --set-string 'mail.host=smtp://relay.example.invalid'
refuses_chart notifications 'a relay port past 65535 fails the render' \
    'which is not a port' --set mail.port=65536
refuses_chart notifications 'a relay port that is a word fails the render' \
    'which is not a port' --set-string mail.port=smtp
refuses_chart notifications 'a cleared sender fails the render' \
    'mail.from is required' --set-string 'mail.from='
refuses_chart notifications 'two senders fail the render' \
    'not one mailbox this chart will accept' --set-string 'mail.from=a@x.invalid;b@y.invalid'
refuses_chart notifications 'a sender with an unbalanced quote fails the render' \
    'not one mailbox this chart will accept' --set-string 'mail.from="Commerce <no-reply@commerce.example.invalid>'
refuses_chart notifications 'plain submission fails the render' \
    'this chart accepts StartTls alone' --set-string mail.security=None
refuses_chart notifications 'anonymous submission fails the render' \
    'mail.userName is required' --set-string 'mail.userName='
refuses_chart notifications 'a relay password with no Secret named fails the render' \
    'mail.passwordSecretRef.name is required' --set mail.passwordSecretRef=null
refuses_chart notifications 'a relay setting with the capability off fails the render' \
    'but a mail setting is set' --set mail.enabled=false
refuses_chart notifications 'the relay off and cleared fails the render' \
    'mail.enabled is false on the notifications chart' \
    --set mail.enabled=false --set mail.port=null --set mail.security=null \
    --set mail.passwordSecretRef=null --set-string 'mail.host=' \
    --set-string 'mail.from=' --set-string 'mail.userName='
# ADR-118's push providers, registered for each platform the worker's apps name: the chart ships no app, so it
# renders no provider key, no signing key and no egress, and an app of a platform makes that provider's block
# required. Only this chart carries a provider block, since a signing key is a credential.
PUSH_APPS="--set-string push.apps[0].appId=com.example.shop --set-string push.apps[0].platform=fcm
    --set-string push.apps[1].appId=com.example.shop.ios --set-string push.apps[1].platform=apns
    --set-string fcm.projectId=commerce --set-string fcm.clientEmail=notifications@commerce.example.invalid
    --set-string apns.teamId=TEAM123456 --set-string apns.keyId=KEY1234567"
PUSH_N="$OUT/notifications-push.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS >"$PUSH_N"
check 'notifications: an fcm app renders its app and FCM'"'"'s keys' \
    sh -c 'grep -q "Push__Apps__0__Platform: \"fcm\"" "$0" && grep -q "Fcm__ProjectId: \"commerce\"" "$0" &&
        grep -q "Fcm__TokenUri: \"https://oauth2.googleapis.com/token\"" "$0"' "$PUSH_N"
check 'notifications: an apns app renders APNs'"'"' keys' \
    in_configmap "$PUSH_N" '^ *Apns__KeyId: "KEY1234567"$'
check 'notifications: each provider'"'"'s signing key is a Secret reference' \
    sh -c 'grep -q "name: Fcm__PrivateKey" "$0" && grep -q "name: Apns__PrivateKey" "$0"' "$PUSH_N"
# Unquoted into the policy, a port of 0443 is octal to YAML.
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS --set-string apns.baseUrl=https://api.push.apple.com:02197/ \
    >"$OUT/notifications-push-zero.yaml"
check 'notifications: a port with a leading zero opens the port it names' \
    test "$(egress_ports "$OUT/notifications-push-zero.yaml" "$(peer_pattern push)")" = '443 2197'
check 'notifications: the providers are an egress rule to the stated peer' grep -q '10.90.0.0/16' "$PUSH_N"
# A third party's port is read from its address (ADR-065), so a provider on another port moves its rule.
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS --set-string apns.baseUrl=https://api.push.apple.com:2197/ \
    >"$OUT/notifications-push-port.yaml"
check 'notifications: an APNs address on another port opens that port' \
    grep -q 'port: 2197' "$OUT/notifications-push-port.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS --set networkPolicy.push.port=8443 >"$OUT/notifications-push-stated.yaml"
check 'notifications: a push port stated wins over the addresses'"'"' own' \
    test "$(egress_ports "$OUT/notifications-push-stated.yaml" "$(peer_pattern push)")" = 8443
# A peer and a port stated with no app: no provider is called, so no rule, and a refusal is no pass either.
if "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set networkPolicy.push.port=8443 >"$OUT/notifications-push-noapp.yaml" 2>&1; then
    check 'notifications: a push port stated with no app renders no rule' \
        sh -c '! grep -q "port: 8443" "$0"' "$OUT/notifications-push-noapp.yaml"
else
    fail 'notifications: a push port stated with no app fails the render — it must render no rule'
fi
check 'notifications: the chart as shipped renders no push key' outside_configmap "$N" '^ *(Push|Fcm|Apns)__'
check 'notifications: the chart as shipped mounts no signing key' sh -c '! grep -q "PrivateKey" "$0"' "$N"
check 'notifications: the chart as shipped opens no push egress' sh -c '! grep -q "10.90.0.0/16" "$0"' "$N"
refuses_chart notifications 'an fcm app with no project fails the render' \
    'fcm.projectId is required' $PUSH_APPS --set-string 'fcm.projectId='
refuses_chart notifications 'an apns team id that is not one word fails the render' \
    'not one printable ASCII word' $PUSH_APPS --set-string 'apns.teamId=TEAM 12345'
refuses_chart notifications 'a plain-HTTP provider fails the render' \
    'HTTPS address this chart will accept' $PUSH_APPS --set-string 'fcm.baseUrl=http://fcm.example.invalid/'
refuses_chart notifications 'a provider with no egress peer stated fails the render' \
    'networkPolicy.push.to is required' $PUSH_APPS --set networkPolicy.push.to=null
refuses_chart notifications 'a signing key with no Secret named fails the render' \
    'apns.privateKeySecretRef.name is required' $PUSH_APPS --set apns.privateKeySecretRef=null
refuses_foreign web-bff 'a provider block on the BFF fails the render' \
    'fcm or apns is set on the web-bff chart' --set-string 'fcm.projectId=commerce'
# ADR-270's provider: the chart ships no address, so it renders no SMS key, no Secret reference and no egress,
# and an address makes the key's Secret and the egress peer required (ADR-285). ADR-126 holds the address empty
# while either track predates SMS, which canary.py's own suite reads.
SMS_N="$OUT/notifications-sms.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set-string sms.baseUrl=https://sms.example.invalid/ >"$SMS_N"
check 'notifications: an SMS provider renders its address' \
    in_configmap "$SMS_N" '^ *Sms__BaseUrl: "https://sms.example.invalid/"$'
check 'notifications: the SMS provider'"'"'s key is a Secret reference' \
    sh -c 'grep -q "name: Sms__ApiKey" "$0" && grep -q "name: \"notifications-sms\"" "$0"' "$SMS_N"
policy_of "$SMS_N" >"$OUT/notifications-sms.policy.yaml"
check 'notifications: the SMS provider is an egress rule to the stated peer on 443' \
    test "$(egress_ports "$OUT/notifications-sms.policy.yaml" 'cidr: 10.88.0.0/16$')" = 443
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set-string sms.baseUrl=https://sms.example.invalid:8443/ \
    >"$OUT/notifications-sms-port.yaml"
policy_of "$OUT/notifications-sms-port.yaml" >"$OUT/notifications-sms-port.policy.yaml"
check 'notifications: an SMS address on another port opens that port' \
    test "$(egress_ports "$OUT/notifications-sms-port.policy.yaml" 'cidr: 10.88.0.0/16$')" = 8443
check 'notifications: the chart as shipped renders no SMS key' outside_configmap "$N" '^ *Sms__'
check 'notifications: the chart as shipped mounts no SMS key' sh -c '! grep -q "Sms__ApiKey" "$0"' "$N"
check 'notifications: the chart as shipped opens no SMS egress' sh -c '! grep -q "10.88.0.0/16" "$0"' "$N"
refuses_chart notifications 'a plain-HTTP SMS provider fails the render' \
    'HTTPS address this chart will accept' --set-string 'sms.baseUrl=http://sms.example.invalid/'
refuses_chart notifications 'an SMS provider with no egress peer stated fails the render' \
    'networkPolicy.sms.to is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set networkPolicy.sms.to=null
refuses_chart notifications 'an SMS provider with no Secret named fails the render' \
    'sms.apiKeySecretRef.name is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set sms.apiKeySecretRef=null
refuses_foreign web-bff 'an SMS provider on the BFF fails the render' \
    'sms is set on the web-bff chart' --set-string 'sms.baseUrl=https://sms.example.invalid/'
# ADR-296's second provider, on the first's terms and only beside it (ADR-297): what an address renders, that the
# chart as shipped mounts and opens none of it, and what the render refuses.
SMS_F="$OUT/notifications-sms-fallback.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string sms.fallback.baseUrl=https://sms-two.example.invalid:8443/ >"$SMS_F"
check 'notifications: a second SMS provider renders its address' \
    in_configmap "$SMS_F" '^ *Sms__Fallback__BaseUrl: "https://sms-two.example.invalid:8443/"$'
check 'notifications: the second SMS provider'"'"'s key is a Secret reference of its own' \
    sh -c 'grep -q "name: Sms__Fallback__ApiKey" "$0" && grep -q "name: \"notifications-sms-fallback\"" "$0"' \
    "$SMS_F"
policy_of "$SMS_F" >"$OUT/notifications-sms-fallback.policy.yaml"
check 'notifications: the second SMS provider is an egress rule to its own peer on its port' \
    test "$(egress_ports "$OUT/notifications-sms-fallback.policy.yaml" 'cidr: 10.87.0.0/16$')" = 8443
check 'notifications: the chart as shipped mounts no second SMS provider'"'"'s key' \
    sh -c '! grep -q "Sms__Fallback__ApiKey" "$0"' "$N"
check 'notifications: the chart as shipped opens no egress to a second SMS provider' \
    sh -c '! grep -q "10.87.0.0/16" "$0"' "$N"
check 'notifications: the first SMS provider alone opens no egress to a second' \
    sh -c '! grep -q "10.87.0.0/16" "$0"' "$SMS_N"
refuses_chart notifications 'a second SMS provider with no first fails the render' \
    'sms.baseUrl names none' --set-string sms.fallback.baseUrl=https://sms-two.example.invalid/
refuses_chart notifications 'a plain-HTTP second SMS provider fails the render' \
    'HTTPS address this chart will accept' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string 'sms.fallback.baseUrl=http://sms-two.example.invalid/'
refuses_chart notifications 'a second SMS provider with no egress peer stated fails the render' \
    'networkPolicy.smsFallback.to is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string sms.fallback.baseUrl=https://sms-two.example.invalid/ --set networkPolicy.smsFallback.to=null
refuses_chart notifications 'a second SMS provider with no Secret named fails the render' \
    'sms.fallback.apiKeySecretRef.name is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string sms.fallback.baseUrl=https://sms-two.example.invalid/ --set sms.fallback.apiKeySecretRef=null
refuses_chart notifications 'a cleared contact source fails the render' \
    'contactSource.baseUrl is required' --set-string 'contactSource.baseUrl='
refuses_chart notifications 'a plain-HTTP contact source fails the render' \
    'HTTPS address this chart will accept' --set-string 'contactSource.baseUrl=http://id.example.invalid/'
refuses_chart notifications 'a realm that is not one path segment fails the render' \
    'not a realm name this chart will accept' --set-string 'contactSource.realm=commerce/x'
refuses_chart notifications 'a realm the authority does not name fails the render' \
    'so the two must agree' --set-string 'contactSource.realm=master'
refuses_chart notifications 'a contact source with the capability off fails the render' \
    'but a contactSource setting is set' --set contactSource.enabled=false
refuses_chart notifications 'the contact source off and cleared fails the render' \
    'contactSource.enabled is false on the notifications chart' \
    --set contactSource.enabled=false --set contactSource.realm=null \
    --set-string 'contactSource.baseUrl='
refuses_chart notifications 'an empty language set fails the render' \
    'must hold at least one language' --set-string 'jurisdiction.languages='
refuses_chart notifications 'a language that is not a tag fails the render' \
    'not a language tag this chart will accept' --set-string 'jurisdiction.languages={EN_gb}'
refuses_chart notifications 'a cleared zone fails the render' \
    'jurisdiction.timeZone is required' --set-string 'jurisdiction.timeZone='
refuses_chart notifications 'a zone that is not an IANA id fails the render' \
    'not an IANA zone id this chart will accept' --set-string 'jurisdiction.timeZone=Europe/../London'
refuses_chart notifications 'a cleared window fails the render' \
    'jurisdiction.orderRetention is required' --set-string 'jurisdiction.orderRetention='
refuses_chart notifications 'a window counted in hours past 23 fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'jurisdiction.logRetention=72:00:00'
refuses_chart notifications 'a jurisdiction the capability is off for fails the render' \
    'but a jurisdiction setting is set' --set jurisdiction.enabled=false
refuses_chart notifications 'the jurisdiction off and cleared fails the render' \
    'jurisdiction.enabled is false on the notifications chart' \
    --set jurisdiction.enabled=false --set-string 'jurisdiction.languages=' \
    --set-string 'jurisdiction.timeZone=' --set-string 'jurisdiction.logRetention=' \
    --set-string 'jurisdiction.contactRetention=' --set-string 'jurisdiction.orderRetention=' \
    --set-string 'jurisdiction.consentRetention=' --set-string 'jurisdiction.required='
refuses_removed notifications jurisdiction.languages \
    'jurisdiction.languages is required on the notifications chart'
refuses_removed notifications jurisdiction.orderRetention \
    'jurisdiction.orderRetention is required on the notifications chart'
refuses_chart notifications 'a cleared give-up age fails the render' \
    'delivery.giveUpAge is required' --set-string 'delivery.giveUpAge='
refuses_chart notifications 'a give-up age that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'delivery.giveUpAge=1 day'
refuses_chart notifications 'a give-up age with the capability off fails the render' \
    'but delivery.giveUpAge is set' --set delivery.enabled=false
refuses_chart notifications 'the give-up age off and cleared fails the render' \
    'delivery.enabled is false on the notifications chart' \
    --set delivery.enabled=false --set-string 'delivery.giveUpAge='
refuses_chart notifications 'client credentials off with a client id fails the render' \
    'identity.clientCredentials is false but identity.clientId is set' \
    --set identity.clientCredentials=false
refuses_chart notifications 'client credentials off and cleared fails the render' \
    'identity.clientCredentials is false on the notifications chart' \
    --set identity.clientCredentials=false --set-string 'identity.clientId='

# ADR-120's required pairs, stated by both Notifications charts: [] is a stated
# none, and the chart's own null is an unstated list. Helm 3 and 4 deliver a
# chart's null and a --set one differently, as nil or as no key, so each case
# accepts either refusal: the library helper's for nil, the capability's for
# no key.
NA="$OUT/notifications-api-capability.yaml"
"$HELM" template notifications-api "$CHARTS_DIR/notifications-api" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" $(overlay_for notifications-api) >"$NA"
check 'notifications-api: the required pairs are in the ConfigMap, in order' \
    in_configmap "$NA" '^ *Jurisdiction__Required__0: "order-placed/email"$'
check "notifications-api: none of the worker's jurisdiction members is in the ConfigMap" \
    sh -c '! grep -Eq "Jurisdiction__(Languages|TimeZone|[A-Za-z]+Retention)" "$0"' "$NA"
# A function rather than a loop, as canary.py refuses a chart list written by hand here.
refuses_unstated_required() {
    local chart="$1"
    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $(field "$chart" overlay | awk 'index($0, "jurisdiction.required=") != 1' |
            sed 's/^/--set-string /' | tr '\n' ' ') >"$OUT/unstated.txt" 2>&1; then
        fail "$chart: the required pairs left at the chart's null render — they must not"
    else
        check "$chart: the required pairs left at the chart's null fail the render" \
            grep -Eq "jurisdiction.required is (unstated|required on the $chart chart)" "$OUT/unstated.txt"
    fi
    refuses_chart "$chart" 'a required pair that is not one fails the render' \
        'not a topic/channel pair this chart will accept' --set-string 'jurisdiction.required={order-placed}'
    refuses_removed "$chart" jurisdiction.required \
        "jurisdiction.required is \(unstated\|required on the $chart chart\)"
}
refuses_unstated_required notifications
refuses_unstated_required notifications-api
refuses_chart notifications-api 'a jurisdiction the capability is off for fails the render' \
    'but a jurisdiction setting is set' --set jurisdiction.enabled=false

refuses_chart notifications 'notifications: mail with no relay peer stated fails the render' \
    'networkPolicy.mail.to is required' --set networkPolicy.mail.to=null

# The admin API is the identity provider's too, so its stated port covers both.
render_policy notifications "$OUT/port-admin.yaml" --set-string 'contactSource.baseUrl=https://id.example.invalid:8443/'
check 'notifications reaches the admin API on its own address port when no port is stated' \
    test "$(egress_ports "$OUT/port-admin.yaml" "$(peer_pattern identity)")" = '443 8443'
render_policy notifications "$OUT/port-admin.yaml" --set-string 'contactSource.baseUrl=https://id.example.invalid:8443/' \
    --set networkPolicy.identity.port=18443
check 'notifications reaches the identity provider and its admin API on the one stated pod port' \
    test "$(egress_ports "$OUT/port-admin.yaml" "$(peer_pattern identity)")" = 18443

# commerce.require trims an address into the ConfigMap, so the policy must read the trimmed text too: a padded
# value passes the shape check and the pod dials it correctly, and an untrimmed port is a hop the policy blocks.
render_policy notifications "$OUT/port-padded.yaml" --set-string 'contactSource.baseUrl= https://id.example.invalid:8443/ '
check 'a padded admin API address opens the port the pod dials' \
    test "$(egress_ports "$OUT/port-padded.yaml" "$(peer_pattern identity)")" = '443 8443'

worker_shape notifications

# A digits-only identifier left unquoted prints as an exponent, and an unquoted `no` as false.
# The user name goes without the overlay's own, whose --set-string would win over it.
if "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(field notifications overlay | awk 'index($0, "mail.userName=") != 1' | sed 's/^/--set-string /' | tr '\n' ' ') \
    --set-json mail.userName=1234567890 >"$OUT/unquoted-user.txt" 2>&1; then
    fail 'an unquoted mail.userName of digits fails the render — it rendered instead'
else
    check 'an unquoted mail.userName of digits fails the render' \
        grep -q 'mail.userName is .* reads as a' "$OUT/unquoted-user.txt"
fi
printf '%s\n' 'push:' '  apps:' '    - { appId: com.example.shop.ios, platform: apns }' 'apns:' \
    '  teamId: 1234567890' '  keyId: "KEY1234567"' >"$OUT/unquoted-team.yaml"
refuses_chart notifications 'an unquoted apns.teamId of digits fails the render' 'apns.teamId is .* reads as a' \
    -f "$OUT/unquoted-team.yaml"

refuses_chart notifications 'a suspended canary is refused (ADR-022)' 'suspended is true on the canary track' \
    --set suspended=true --set canary.enabled=true --set autoscaling.enabled=false

reaches_by_port notifications identity 443

reaches_by_port notifications mail 587

judge_capability mail mail.enabled \
    --set mail.enabled=true \
    --set-string mail.host=relay.example.invalid --set mail.port=587 \
    --set-string mail.from=no-reply@commerce.example.invalid \
    --set-string mail.security=StartTls --set-string mail.userName=relay-user \
    --set-string mail.passwordSecretRef.name=the-relay \
    --set-string mail.passwordSecretRef.key=password
